using FrameworkOnCore.Studio;

namespace FrameworkOnCore.Tests;

/// <summary>
/// The containers Studio removes when it stops and when it starts again after it was killed: those of its labels
/// (foc.studio, and foc.studio.data its data folder's), not another Studio's.
/// </summary>
public sealed class StudioContainersTests
{
    [Fact]
    public void Ours_are_the_instances_and_those_without_the_data_label()
    {
        var me = Containers.Instance(Path.Combine(Path.GetTempPath(), "studio-a"));
        var other = Containers.Instance(Path.Combine(Path.GetTempPath(), "studio-b"));
        Assert.NotEqual(me, other);
        var ps = $"c1\tid1\t{me}\r\nc2\tid2\t{other}\nc3\tid3\t\nc4\tid4\n\n";
        Assert.Equal([("c1", "id1"), ("c3", "id3"), ("c4", "id4")], Containers.Ours(ps, me));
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
