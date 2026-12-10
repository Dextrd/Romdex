using Romdex.Core.Tests.Support;

namespace Romdex.Core.Tests;

/// <summary>The core's image restores every project before it builds, so one added without its line there breaks the build.</summary>
public sealed class DockerfileTests
{
    [Fact]
    public void The_core_image_restores_every_project_it_builds()
    {
        var root = TestRepository.Root;
        var dockerfile = File.ReadAllText(Path.Combine(root, "docker", "core.Dockerfile"));
        var projects = Directory.GetDirectories(Path.Combine(root, "src"))
            .Select(d => Path.Combine(d, Path.GetFileName(d) + ".csproj"))
            .Where(File.Exists)
            .Select(p => Path.GetRelativePath(root, p).Replace('\\', '/'))
            .ToList();
        Assert.NotEmpty(projects);
        Assert.All(projects, p => Assert.Contains($"COPY {p} ", dockerfile, StringComparison.Ordinal));
    }
}
