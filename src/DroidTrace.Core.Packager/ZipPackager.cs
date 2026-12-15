using System.IO.Compression;
using System.Text;

namespace DroidTrace.Core.Packager;

/// <summary>
/// 流式 ZIP 归档器：目录保持 logs/ dumps/ media/ 结构，summary.md 与 manifest.json 置于根。
/// 先写临时文件、成功后再原子替换，避免中断时留下损坏包。不覆盖已存在的目标文件。
/// </summary>
public sealed class ZipPackager
{
    /// <summary>
    /// 打包 sourceDir 下的内容，并写入额外的文本文档（如 summary.md、manifest.json）。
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
                            await es.WriteAsync(Encoding.UTF8.GetBytes(content), ct).ConfigureAwait(false);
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
                            await using var src = File.OpenRead(full);
                            await src.CopyToAsync(target, ct).ConfigureAwait(false);
                        }
                    }
                }
                await fileStream.FlushAsync(ct).ConfigureAwait(false);
            }

            // 不覆盖：目标已存在时抛 IOException，交由上层转为错误提示，避免销毁用户已有文件。
            File.Move(tempPath, fullOut);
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
