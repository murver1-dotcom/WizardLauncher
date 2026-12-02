// layer: test | responsibility: same simple base name, wrong namespace — must NOT be detected
namespace Other
{
    public abstract class GameClient { }
}

public sealed class EntryPoint : Other.GameClient { }
