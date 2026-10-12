namespace BBDownT.Tests;

// File tests share ownership bookkeeping, not business fixtures or assertions.
internal sealed class MediaTestDirectory : IDisposable
{
    private readonly HashSet<string> files = [];
    private readonly List<string> directories = [];
    internal string Root { get; } = Path.Combine(Path.GetTempPath(), "bbdownt-media-" + Guid.NewGuid().ToString("N"));

    internal MediaTestDirectory()
    {
        Directory.CreateDirectory(Root);
        directories.Add(Root);
    }

    internal string FilePath(string name)
    {
        var path = Path.Combine(Root, name);
        files.Add(path);
        return path;
    }

    internal string Write(string name, string contents)
    {
        var path = FilePath(name);
        File.WriteAllText(path, contents);
        return path;
    }

    internal string CreateDirectory(string name)
    {
        var path = Path.Combine(Root, name);
        Directory.CreateDirectory(path);
        directories.Add(path);
        return path;
    }

    public void Dispose()
    {
        // 被测代码可能已经把文件删掉(例如清扫暂存文件), 这里只管还剩的
        foreach (var file in files) if (File.Exists(file)) File.Delete(file);
        for (var i = directories.Count - 1; i >= 0; i--)
            if (Directory.Exists(directories[i])) Directory.Delete(directories[i]);
    }
}
