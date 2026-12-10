using FrameworkOnCore.Studio;

namespace FrameworkOnCore.Tests;

/// <summary>
/// The containers Studio removes when it stops and when it starts again after it was killed: those of its labels
/// (foc.studio, and foc.studio.data its data folder's), not another Studio's.
/// </summary>
public sealed class StudioContainersTests
{
    [Fact]
    public void Ours_are_the_instances_only()
    {
        var me = Containers.Instance(Path.Combine(Path.GetTempPath(), "studio-a"));
        var other = Containers.Instance(Path.Combine(Path.GetTempPath(), "studio-b"));
        Assert.NotEqual(me, other);
        // another Studio's, and those of a Studio before the label (another one may run them now): not ours
        var ps = $"c1\tid1\t{me}\r\nc2\tid2\t{other}\nc3\tid3\t\nc4\tid4\nc5\tid5\t{me}\n\n";
        Assert.Equal([("c1", "id1"), ("c5", "id5")], Containers.Ours(ps, me));
    }

    [Fact]
    public void The_instance_is_the_folders_whatever_its_spelling()
    {
        var data = Path.Combine(Path.GetTempPath(), "studio-a");
        Assert.Equal(Containers.Instance(data), Containers.Instance(data + Path.DirectorySeparatorChar));
        Assert.Matches("^[0-9a-f]{16}$", Containers.Instance(data));
        if (OperatingSystem.IsWindows()) Assert.Equal(Containers.Instance(data), Containers.Instance(data.ToUpperInvariant()));
    }

    [Fact]
    public void Nothing_listed_is_nothing_ours() => Assert.Empty(Containers.Ours("", "x"));
}
