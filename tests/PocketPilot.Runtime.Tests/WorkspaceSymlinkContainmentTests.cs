using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;
using Xunit;

namespace PocketPilot.Runtime.Tests;

/// <summary>
/// Tests physical-path containment for workspace file reads and writes.
/// Cases cover file links, directory links, a linked workspace root, and normal nested paths that must remain usable.
/// The symlink-specific cases are skipped during discovery when the host cannot create symbolic links.
/// </summary>
public sealed class WorkspaceSymlinkContainmentTests : IDisposable
{
    private readonly string _workspace;
    private readonly string _outside;
    private readonly WorkspaceFileGitService _service;

    public WorkspaceSymlinkContainmentTests()
    {
        string parent = Path.Combine(Path.GetTempPath(), "pp-link-test-" + Guid.NewGuid().ToString("N"));
        _workspace = Path.Combine(parent, "workspace");
        _outside = Path.Combine(parent, "outside");
        Directory.CreateDirectory(_workspace);
        Directory.CreateDirectory(_outside);
        _service = new WorkspaceFileGitService(new AppConfig
        {
            AllowedRoots = [_workspace],
            DataDir = Path.Combine(parent, ".data"),
        });
    }

    [SymlinkSupportFact]
    public void ReadFile_RejectsFileSymlinkToOutsideWorkspace()
    {
        string outsideFile = Path.Combine(_outside, "secret.txt");
        File.WriteAllText(outsideFile, "outside secret");
        File.CreateSymbolicLink(Path.Combine(_workspace, "secret-link.txt"), outsideFile);

        Assert.Throws<InvalidOperationException>(() => _service.ReadFile(_workspace, "secret-link.txt"));
    }

    [SymlinkSupportFact]
    public void WriteFile_RejectsDirectorySymlinkToOutsideWorkspace()
    {
        string outsideFile = Path.Combine(_outside, "keep.txt");
        File.WriteAllText(outsideFile, "unchanged");
        Directory.CreateSymbolicLink(Path.Combine(_workspace, "outside-link"), _outside);

        Assert.Throws<InvalidOperationException>(() =>
            _service.WriteFile(_workspace, Path.Combine("outside-link", "keep.txt"), "overwritten"));
        Assert.Equal("unchanged", File.ReadAllText(outsideFile));
    }

    [SymlinkSupportFact]
    public void ReadFile_RejectsWorkspaceRootSymlinkToOutsideAllowedRoot()
    {
        string outsideFile = Path.Combine(_outside, "secret.txt");
        File.WriteAllText(outsideFile, "outside secret");
        string linkedWorkspace = Path.Combine(_workspace, "linked-workspace");
        Directory.CreateSymbolicLink(linkedWorkspace, _outside);

        Assert.Throws<InvalidOperationException>(() => _service.ReadFile(linkedWorkspace, "secret.txt"));
    }

    [Fact]
    public void ReadAndWriteFile_PreserveNormalInWorkspacePaths()
    {
        _service.WriteFile(_workspace, Path.Combine("nested", "note.txt"), "inside workspace");

        FileContentDto content = _service.ReadFile(_workspace, Path.Combine("nested", "note.txt"));

        Assert.Equal("inside workspace", content.Content);
    }

    public void Dispose()
    {
        string parent = Directory.GetParent(_workspace)!.FullName;
        try
        {
            if (Directory.Exists(parent)) Directory.Delete(parent, recursive: true);
        }
        catch { }
    }

}

/// <summary>
/// Runs a test only when the current host can create both file and directory symbolic links.
/// The capability check occurs when xUnit discovers the test so unsupported hosts receive a static skip.
/// </summary>
public sealed class SymlinkSupportFactAttribute : FactAttribute
{
    public SymlinkSupportFactAttribute()
    {
        string probe = Path.Combine(Path.GetTempPath(), "pp-link-probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(probe);
        try
        {
            string targetFile = Path.Combine(probe, "target.txt");
            string targetDirectory = Path.Combine(probe, "target-directory");
            File.WriteAllText(targetFile, "probe");
            Directory.CreateDirectory(targetDirectory);
            File.CreateSymbolicLink(Path.Combine(probe, "file-link"), targetFile);
            Directory.CreateSymbolicLink(Path.Combine(probe, "directory-link"), targetDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Skip = $"Symbolic links are unavailable in this environment: {ex.Message}";
        }
        finally
        {
            try { Directory.Delete(probe, recursive: true); } catch { }
        }
    }
}
