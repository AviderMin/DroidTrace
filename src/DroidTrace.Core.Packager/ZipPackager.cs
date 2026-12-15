using System.IO.Compression;
using System.Text;

namespace DroidTrace.Core.Packager;

/// <summary>
/// 流式 ZIP 归档器：采用快速压缩级别，文本文件按需脱敏，已知二进制原样拷贝。
/// 目录保持 logs/ dumps/ media/ 结构，summary.md 与 manifest.json 置于根。
/// 先写临时文件、成功后再原子替换，避免中断时留下损坏包。
/// </summary>
public sealed class ZipPackager
{
    // 已知二进制扩展名：这些原样拷贝，其余（含无扩展名）默认按文本脱敏，避免未知文本漏脱敏。
    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp",
        ".mp4", ".mov", ".mkv", ".h264", ".h265", ".hevc",
        ".mp3", ".wav", ".amr",
        ".zip", ".gz", ".tgz", ".7z", ".tar", ".bin",
        ".so", ".apk", ".jar", ".dmp", ".db",
    };

    private readonly RedactionOptions _redaction;

    public ZipPackager(RedactionOptions? redaction = null)
    {
        // fail-safe：未显式指定时默认脱敏（与 Redactor 的安全默认一致）。
        _redaction = redaction ?? RedactionOptions.All;
    }

    /// <summary>判断某相对路径应按文本（需脱敏）还是二进制（原样）处理。未知/无扩展名按文本。</summary>
    public static bool IsTextContent(string relativePath)
    {
        var ext = Path.GetExtension(relativePath);
        return !BinaryExtensions.Contains(ext);
    }

    /// <summary>
    /// 打包 sourceDir 下的 logs/ dumps/ media/ 等内容，并写入额外的文本文档（如 summary.md、manifest.json）。
    /// </summary>
    public async Task<string> PackageAsync(
        string sourceDir,
        string outputZipPath,
        IReadOnlyDictionary<string, string>? textEntries = null,
        CancellationToken ct = default)
    {
        var fullOut = Path.GetFullPath(outputZipPath);
        var outDir = Path.GetDirectoryName(fullOut);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        var tempPath = fullOut + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
            {
                using (var archive = new ZipArchive(fileStream, ZipArchiveMode.Create, leaveOpen: true))
                {
                    var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    // 1) 额外文本文档
                    if (textEntries is not null)
                    {
                        foreach (var (name, content) in textEntries)
                        {
                            var entryName = SanitizeEntryName(name);
                            if (entryName is null || !written.Add(entryName))
                                continue;
                            var entry = archive.CreateEntry(entryName, CompressionLevel.Fastest);
                            await using var es = entry.Open();
                            var redacted = Redactor.Redact(content, _redaction);
                            await es.WriteAsync(Encoding.UTF8.GetBytes(redacted), ct).ConfigureAwait(false);
                        }
                    }

                    // 2) 目录树（跳过符号链接，避免越界/递归）
                    if (Directory.Exists(sourceDir))
                    {
                        var enumOptions = new EnumerationOptions
                        {
                            RecurseSubdirectories = true,
                            AttributesToSkip = FileAttributes.ReparsePoint,
                            IgnoreInaccessible = true,
                        };
                        foreach (var path in Directory.EnumerateFiles(sourceDir, "*", enumOptions))
                        {
                            var full = Path.GetFullPath(path);
                            if (string.Equals(full, fullOut, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(full, tempPath, StringComparison.OrdinalIgnoreCase))
                                continue;

                            var relative = SanitizeEntryName(Path.GetRelativePath(sourceDir, full));
                            if (relative is null || !written.Add(relative))
                                continue;

                            var entry = archive.CreateEntry(relative, CompressionLevel.Fastest);
                            await using var target = entry.Open();
                            if (IsTextContent(relative))
                            {
                                await using var src = File.OpenRead(full);
                                await Redactor.RedactStreamAsync(src, target, _redaction, ct).ConfigureAwait(false);
                            }
                            else
                            {
                                await using var src = File.OpenRead(full);
                                await src.CopyToAsync(target, ct).ConfigureAwait(false);
                            }
                        }
                    }
                }
                await fileStream.FlushAsync(ct).ConfigureAwait(false);
            }

            File.Move(tempPath, fullOut, overwrite: true);
            return fullOut;
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* 清理尽力而为 */ }
            throw;
        }
    }

    /// <summary>净化 ZIP 条目名：统一分隔符、剥离绝对路径/盘符、拒绝 .. 段。非法返回 null。</summary>
    private static string? SanitizeEntryName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var normalized = name.Replace('\\', '/').TrimStart('/');
        // 去掉盘符，如 C:/xxx
        if (normalized.Length >= 2 && normalized[1] == ':' && char.IsLetter(normalized[0]))
            normalized = normalized[2..].TrimStart('/');

        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var safe = new List<string>(parts.Length);
        foreach (var p in parts)
        {
            if (p == ".")
                continue;
            if (p == "..")
                return null; // 拒绝路径穿越
            safe.Add(p);
        }
        return safe.Count == 0 ? null : string.Join('/', safe);
    }
}
