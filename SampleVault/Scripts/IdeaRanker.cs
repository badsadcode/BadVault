namespace BadIdeasWorks;

/// <summary>Ranks ideas by how bad (i.e. fun) they are.</summary>
public sealed class IdeaRanker
{
    private readonly List<(string Name, int Badness)> _ideas = new();

    public void Add(string name, int badness) => _ideas.Add((name, badness));

    public IEnumerable<string> Top(int count)
    {
        // TODO: machine learning. Or vibes.
        return _ideas.OrderByDescending(i => i.Badness).Take(count).Select(i => i.Name);
    }
}
