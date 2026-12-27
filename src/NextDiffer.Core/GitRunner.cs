using System.Diagnostics;
using System.Text;

namespace NextDiffer.Core;

/// <summary>Runs git.exe in one repository. Nothing here writes to the working tree, index or local branches.</summary>
public sealed class GitRunner(string workingDirectory)
{
    public string WorkingDirectory { get; } = workingDirectory;

    public async Task<string> TextAsync(CancellationToken ct, params string[] args) =>
        Encoding.UTF8.GetString(await BytesAsync(ct, args));

    /// <summary>Returns the trimmed output, or null when git exits with an error.</summary>
    public async Task<string?> TryTextAsync(CancellationToken ct, params string[] args)
    {
        var (exitCode, output, _) = await RunAsync(args, false, ct);
        return exitCode == 0 ? Encoding.UTF8.GetString(output).Trim() : null;
    }

    public async Task<byte[]> BytesAsync(CancellationToken ct, params string[] args)
    {
        var (exitCode, output, error) = await RunAsync(args, false, ct);
        return exitCode == 0 ? output : throw Failure(args, exitCode, error);
    }

    /// <param name="allowPrompt">Whether the credential manager may show a sign-in window.</param>
    public async Task NetworkAsync(bool allowPrompt, CancellationToken ct, params string[] args)
    {
        var (exitCode, _, error) = await RunAsync(args, allowPrompt, ct);
        if (exitCode != 0) throw Failure(args, exitCode, error);
    }

    private static GitException Failure(string[] args, int exitCode, string error) =>
        new(string.IsNullOrWhiteSpace(error) ? $"git {args[0]} failed with exit code {exitCode}" : error.Trim());

    private async Task<(int ExitCode, byte[] Output, string Error)> RunAsync(
        string[] args, bool allowPrompt, CancellationToken ct)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["LC_ALL"] = "C";
        if (!allowPrompt) start.Environment["GCM_INTERACTIVE"] = "never";
        foreach (var arg in args) start.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new GitException($"Could not start git: {e.Message}");
        }

        process.StandardInput.Close();
        try
        {
            using var output = new MemoryStream();
            var copy = process.StandardOutput.BaseStream.CopyToAsync(output, ct);
            var error = process.StandardError.ReadToEndAsync(ct);
            await Task.WhenAll(copy, error);
            await process.WaitForExitAsync(ct);
            return (process.ExitCode, output.ToArray(), await error);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { /* already exited */ }
            throw;
        }
    }
}
