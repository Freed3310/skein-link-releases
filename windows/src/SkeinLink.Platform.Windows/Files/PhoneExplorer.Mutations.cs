using SkeinLink.Core.Protocol;

namespace SkeinLink.Platform.Windows.Files;

public sealed partial class PhoneExplorer
{
    private async Task MutateAsync(string action, string[] ids, string name, CancellationToken ct, string destination = "")
    {
        if (_mutate == null) throw new IOException("Phone operations unavailable");
        ct.ThrowIfCancellationRequested();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(45));
        await _mutate(new Message.StorageMutationRequest(Guid.NewGuid().ToString(), action, ids, destination, name), limit.Token);
    }

    private static void VerifyCurrent(List<StorageEntry> entries, StorageEntry old)
    {
        if (!entries.Any(e => e.EntryId == old.EntryId && e.Name == old.Name && e.IsDirectory == old.IsDirectory &&
            (old.IsDirectory || (e.SizeBytes == old.SizeBytes && e.ModifiedAt == old.ModifiedAt))))
            throw new IOException("Phone item changed");
    }

    private async Task ApplyChangeAsync(string path, Change change,
        Func<string, FileStream, CancellationToken, Task> upload, CancellationToken ct)
    {
        string parent = Path.GetDirectoryName(path)!;
        if (!_populated.TryGetValue(parent, out var directory))
        {
            if (change.Original == null || !_nodes.TryGetValue(FindKey(parent), out var target) || !target.Entry.IsDirectory)
                return;
            directory = target.Entry.EntryId;
        }
        _nodes.TryGetValue(change.Key, out var node);
        if (change.Deleted && !Path.Exists(path))
        {
            if (node == null || !Paths.Equals(node.Path, path) || !Directory.Exists(parent)) return;
            var current = await ListAsync(directory, ct);
            if (Path.Exists(path) || !Directory.Exists(parent) || _created.ContainsKey(path)) return;
            VerifyCurrent(current, node.Entry);
            if (node.Entry.IsDirectory)
            {
                if (_populated.ContainsKey(path))
                    await VerifyTreeAsync(path, node.Entry.EntryId, ct);
                else if (current.Single(e => e.EntryId == node.Entry.EntryId).ModifiedAt != node.Entry.ModifiedAt)
                    throw new IOException("Phone folder changed");
            }
            if (Path.Exists(path) || _created.ContainsKey(path)) return;
            if (_lostEvents || _created.Values.Any(c => c.Key == change.Key && c.Original != null))
                throw new IOException("Uncertain deletion");
            await MutateAsync("delete", [node.Entry.EntryId], "", ct);
            ForgetTree(path);
            return;
        }
        if (!Path.Exists(path)) return;
        if (node != null && change.Original != null && Paths.Equals(node.Path, change.Original) && node.Path != path)
        {
            var sourceParent = Path.GetDirectoryName(node.Path)!;
            bool moving = !Paths.Equals(sourceParent, parent);
            if (!_populated.TryGetValue(sourceParent, out var sourceId) || PlaceholderKey(path) != change.Key)
                throw new IOException("Unknown source");
            var current = await ListAsync(sourceId, ct);
            VerifyCurrent(current, node.Entry);
            string name = Path.GetFileName(path);
            var destination = moving ? await ListAsync(directory, ct) : current;
            if (destination.Any(e => e.EntryId != node.Entry.EntryId && Paths.Equals(e.Name, name)))
                throw new IOException("Name conflict");
            await MutateAsync(moving ? "move" : "rename", [node.Entry.EntryId], name, ct, moving ? directory : "");
            var renamed = (await ListAsync(directory, ct)).Single(e => e.Name == name);
            await RebindAsync(change.Key, node, path, renamed, ct);
            ConfirmMove(path, change.Key, renamed);
            return;
        }
        if (Directory.Exists(path))
        {
            if (node == null) await CreateTreeAsync(path, directory, upload, ct);
            return;
        }
        await SendNewFileAsync(path, change.Key, upload, ct);
    }

    private void ForgetTree(string path)
    {
        foreach (var item in _nodes.Where(n => Paths.Equals(path, n.Value.Path) ||
            n.Value.Path.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
        {
            _nodes.TryRemove(item.Key, out _);
            _populated.TryRemove(item.Value.Path, out _);
        }
    }

    private async Task VerifyTreeAsync(string path, string directory, CancellationToken ct)
    {
        var known = _nodes.Values.Where(n => Paths.Equals(Path.GetDirectoryName(n.Path), path))
            .ToDictionary(n => n.Entry.EntryId);
        foreach (var item in await ListAsync(directory, ct))
        {
            if (!known.TryGetValue(item.EntryId, out var child) || item.IsDirectory != child.Entry.IsDirectory)
                throw new IOException("Phone folder changed");
            if (item.IsDirectory && _populated.ContainsKey(child.Path))
                await VerifyTreeAsync(child.Path, item.EntryId, ct);
            else if (item.SizeBytes != child.Entry.SizeBytes || item.ModifiedAt != child.Entry.ModifiedAt)
                throw new IOException("Phone item changed");
        }
    }

    private async Task RebindAsync(int key, Node old, string path, StorageEntry entry, CancellationToken ct)
    {
        _nodes[key] = new Node(path, entry);
        if (!entry.IsDirectory || !_populated.TryRemove(old.Path, out _)) return;
        _populated[path] = entry.EntryId;
        var children = (await ListAsync(entry.EntryId, ct)).ToDictionary(e => e.Name, Paths);
        foreach (var child in _nodes.Where(p => Paths.Equals(Path.GetDirectoryName(p.Value.Path), old.Path)).ToArray())
        {
            if (children.TryGetValue(child.Value.Entry.Name, out var saved))
                await RebindAsync(child.Key, child.Value, Path.Combine(path, saved.Name), saved, ct);
        }
    }

    private async Task CreateTreeAsync(string path, string parentId,
        Func<string, FileStream, CancellationToken, Task> upload, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return;
        string parentLocal = Path.GetDirectoryName(path)!;
        if (_durableTree != null && TryResolveDirectoryPath(parentLocal, out var volumeId, out var parentRel))
        {
            await _durableTree(volumeId, parentRel, parentId, path,
                (folderPath, savedDir) =>
                {
                    if (Directory.Exists(folderPath) && FindKey(folderPath) == 0)
                        try { AdoptFolder(folderPath, savedDir); } catch { }
                },
                (fileStream, savedFile) =>
                {
                    if (FindKey(fileStream.Name) == 0)
                        try { Adopt(fileStream, savedFile); } catch { }
                },
                ct);
            return;
        }
        var name = Path.GetFileName(path);
        if ((await ListAsync(parentId, ct)).Any(e => Paths.Equals(name, e.Name))) throw new IOException("Name conflict");
        await MutateAsync("mkdir", [parentId], name, ct);
        var saved = (await ListAsync(parentId, ct)).Single(e => e.Name == name && e.IsDirectory);
        AdoptFolder(path, saved);
        foreach (var child in Directory.EnumerateFileSystemEntries(path))
        {
            ct.ThrowIfCancellationRequested();
            if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) continue;
            if (Directory.Exists(child)) await CreateTreeAsync(child, saved.EntryId, upload, ct);
            else if (IsCandidate(child)) await SendNewFileAsync(child, 0, upload, ct);
        }
    }
}
