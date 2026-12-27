using System.Diagnostics;
using NextDiffer.Core;

namespace NextDiffer.Core.Tests;

/// <summary>A generated repository with its own local "origin". Never touches real repositories or git config.</summary>
public sealed class SampleRepo : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("nextdiffer-test-").FullName;

    public SampleRepo(string defaultBranch = "master")
    {
        Origin = System.IO.Path.Combine(_root, "origin.git");
        Path = System.IO.Path.Combine(_root, "work");
        Directory.CreateDirectory(Path);
        Run(_root, "init", "-q", "--bare", "-b", defaultBranch, Origin);
        Git("init", "-q", "-b", defaultBranch);
        Git("remote", "add", "origin", Origin);
        Write("src/app.cs", string.Concat(Enumerable.Range(1, 30).Select(i => $"line {i}\n")));
        Write("src/old name.txt", "one\ntwo\nthree\nfour\nfive\n");
        Write("gone.txt", "bye\n");
        Commit("Initial");
        Git("push", "-q", "-u", "origin", defaultBranch);
        Git("remote", "set-head", "origin", "-a");
        Repository = new GitRepository(Path);
    }

    public string Path { get; }
    public string Origin { get; }
    public GitRepository Repository { get; }

    public void Write(string file, string text) => Write(file, System.Text.Encoding.UTF8.GetBytes(text));

    public void Write(string file, byte[] bytes)
    {
        var full = System.IO.Path.Combine(Path, file);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
    }

    public void Commit(string message)
    {
        Git("add", "-A");
        Git("commit", "-q", "-m", message);
    }

    public string Git(params string[] args) => Run(Path, args);

    public static string Run(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true,
        };
        string[] config =
        [
            "-c", "user.name=Sample Author", "-c", "user.email=sample@example.invalid", "-c", "commit.gpgsign=false",
            "-c", "core.autocrlf=false", "-c", "core.hooksPath=",
        ];
        foreach (var arg in config.Concat(args)) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0
            ? output.Trim()
            : throw new InvalidOperationException($"git {string.Join(' ', args)}: {error.Result}");
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }
}
