using System.IO.Compression;
using System.Text;

namespace DroidTrace.Core.Packager;

/// <summary>
/// 流式 ZIP 归档器：采用快速压缩级别，文本文件按需脱敏，媒体二进制原样拷贝。
/// 目录保持 logs/ dumps/ media/ 结构，summary.md 与 manifest.json 置于根。
/// </summary>
public sealed class ZipPackager
{
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".log", ".json", ".md", ".xml", ".prop", ".csv", ".yaml", ".yml",
    };

    private readonly RedactionOptions _redaction;

    public ZipPackager(RedactionOptions? redaction = null)
    {
        _redaction = redaction ?? RedactionOptions.None;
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

        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        await using var fileStream = new FileStream(fullOut, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true);
        using var archive = new ZipArchive(fileStream, ZipArchiveMode.Create, leaveOpen: true);

        // 1) 额外文本文档
        if (textEntries is not null)
        {
            foreach (var (name, content) in textEntries)
            {
                var entryName = name.Replace('\\', '/');
                if (!written.Add(entryName))
                    continue;
                var entry = archive.CreateEntry(entryName, CompressionLevel.Fastest);
                await using var es = entry.Open();
                var redacted = Redactor.Redact(content, _redaction);
                await es.WriteAsync(Encoding.UTF8.GetBytes(redacted), ct).ConfigureAwait(false);
            }
        }

        // 2) 目录树
        if (Directory.Exists(sourceDir))
        {
            foreach (var path in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                var full = Path.GetFullPath(path);
                if (string.Equals(full, fullOut, StringComparison.OrdinalIgnoreCase))
                    continue;
                var relative = Path.GetRelativePath(sourceDir, full).Replace('\\', '/');
                if (!written.Add(relative))
                    continue;

                var entry = archive.CreateEntry(relative, CompressionLevel.Fastest);
                await using var target = entry.Open();
                if (TextExtensions.Contains(Path.GetExtension(relative)))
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

        return fullOut;
    }
}
