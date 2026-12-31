using SkeinLink.Core.Protocol;

namespace SkeinLink.Core.Files;

public sealed record FileBrowserLocation(string Id, string Name);

public abstract record FileBrowserPathRecoveryStep
{
    public sealed record List(string DirectoryId, int Offset) : FileBrowserPathRecoveryStep;
    public sealed record Finish(IReadOnlyList<FileBrowserLocation> Path) : FileBrowserPathRecoveryStep;
}

public sealed class FileBrowserPathRecovery
{
    private readonly IReadOnlyList<FileBrowserLocation> _target;
    private readonly List<FileBrowserLocation> _resolved;
    private int _depth = 1;

    public FileBrowserPathRecovery(IReadOnlyList<FileBrowserLocation> path)
    {
        _target = path.ToList();
        _resolved = [path.Count > 0 ? path[0] : new FileBrowserLocation("", "Storage")];
    }

    public FileBrowserPathRecoveryStep Consume(
        IReadOnlyList<StorageEntry> entries,
        int offset,
        int totalCount,
        int limit)
    {
        if (_depth >= _target.Count)
            return new FileBrowserPathRecoveryStep.Finish(_resolved);

        var wanted = _target[_depth];
        var match = entries.FirstOrDefault(e => e.IsDirectory && e.EntryId == wanted.Id)
            ?? entries.FirstOrDefault(e => e.IsDirectory && string.Equals(e.Name, wanted.Name, StringComparison.OrdinalIgnoreCase));

        if (match is not null)
        {
            _resolved.Add(new FileBrowserLocation(match.EntryId, match.Name));
            _depth++;
            if (_depth >= _target.Count)
                return new FileBrowserPathRecoveryStep.Finish(_resolved);
            return new FileBrowserPathRecoveryStep.List(match.EntryId, 0);
        }

        int nextOffset = offset + Math.Max(1, limit);
        if (nextOffset < totalCount)
            return new FileBrowserPathRecoveryStep.List(_resolved[^1].Id, nextOffset);

        return new FileBrowserPathRecoveryStep.Finish(_resolved);
    }
}
