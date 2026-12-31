using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows.Files;
using Xunit;

namespace SkeinLink.Integration.Tests;

public class PhoneExplorerTests
{
    [Fact]
    public async Task TemporaryCopyExpiresAfterLastCloseAndDisconnect()
    {
        var dir = Path.Combine(Path.GetTempPath(), "SkeinTest" + Guid.NewGuid().ToString("N"));
        int reads = 0, writes = 0;
        Task<Message.StorageListResponse> List(string id, int offset, CancellationToken ct)
        {
            StorageEntry[] items = id == "" ? [new("volume-test", "Test", "", 0, 0, true)] :
                [new("file", "Test.bin", "", 8193, 0, false)];
            return Task.FromResult(new Message.StorageListResponse("id", id, "", "", offset, 1, items));
        }
        using (var phone = await PhoneExplorer.OpenAsync(dir, "Skein test", List,
            (_, deliver, _, _) => { reads++; deliver(new MemoryStream(new byte[8193])); return Task.CompletedTask; },
            default, (_, _, _) => { writes++; return Task.CompletedTask; },
            mutate: (_, _) => { writes++; return Task.CompletedTask; }))
        {
            var volume = Assert.Single(Directory.GetDirectories(phone.Folder));
            using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "cmd.exe", $"/d /c dir /b \"{volume}\"") { UseShellExecute = false, RedirectStandardOutput = true })!;
            await proc.WaitForExitAsync();
            var file = Path.Combine(volume, "Test.bin");
            Assert.Equal(8193, File.ReadAllBytes(file).Length);
            await Task.Delay(TimeSpan.FromSeconds(8));
            var start = new System.Diagnostics.ProcessStartInfo("powershell.exe") { UseShellExecute = false };
            start.Environment["SKEIN_TEST_FILE"] = file;
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add("$f = [IO.File]::OpenRead($env:SKEIN_TEST_FILE); " +
                "try { if ($f.ReadByte() -ne 0) { exit 1 }; Start-Sleep 3 } finally { $f.Dispose() }");
            using var consumer = System.Diagnostics.Process.Start(start)!;
            await consumer.WaitForExitAsync();
            Assert.Equal(0, consumer.ExitCode);
            Assert.False(File.GetAttributes(file).HasFlag(FileAttributes.Offline));
            Assert.Equal(1, reads);
            await Task.Delay(TimeSpan.FromSeconds(53));
            Assert.False(File.GetAttributes(file).HasFlag(FileAttributes.Offline));
            for (int i = 0; i < 24 && !File.GetAttributes(file).HasFlag(FileAttributes.Offline); i++)
                await Task.Delay(500);
            Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.Offline));
            Assert.Equal(1, reads);
            Assert.Equal(8193, File.ReadAllBytes(file).Length);
            Assert.Equal(8193, File.ReadAllBytes(file).Length);
            Assert.Equal(2, reads);
            Assert.Equal(0, writes);
        }
        Directory.Delete(Path.Combine(dir, "Explorer"));
        Directory.Delete(dir);
    }

    [Fact]
    public async Task MoveUsesOnlyMetadataAndRebindsChild()
    {
        var dir = Path.Combine(Path.GetTempPath(), "SkeinTest" + Guid.NewGuid().ToString("N"));
        int bytes = 0;
        var requests = new List<Message.StorageMutationRequest>();
        Task<Message.StorageListResponse> List(string id, int offset, CancellationToken ct)
        {
            StorageEntry[] items = id switch
            {
                "" => [new("volume-test", "Test", "", 0, 0, true)],
                "volume-test" when requests.Count == 0 => [new("a", "A", "", 0, 0, true), new("b", "B", "", 0, 0, true)],
                "volume-test" when requests.Count == 1 => [new("b", "B", "", 0, 0, true)],
                "volume-test" => [new("b", "B", "", 0, 0, true), new("out", "X.bin", "", 9, 0, false)],
                "b" when requests.Count > 0 => [new("ba", "A", "", 0, 0, true)],
                "a" or "ba" => [new(id + "x", "X.bin", "", 9, 0, false)],
                _ => []
            };
            return Task.FromResult(new Message.StorageListResponse("id", id, "", "", offset, items.Length, items));
        }
        using (var phone = await PhoneExplorer.OpenAsync(dir, "Skein test", List,
            (_, _, _, _) => { bytes++; throw new IOException(); }, default,
            (_, _, _) => { bytes++; throw new IOException(); },
            mutate: (request, _) => { requests.Add(request); return Task.CompletedTask; }))
        {
            var volume = Assert.Single(Directory.GetDirectories(phone.Folder));
            var a = Path.Combine(volume, "A");
            var b = Path.Combine(volume, "B");
            foreach (var path in new[] { volume, a, b })
            {
                using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    "cmd.exe", $"/d /c dir /b \"{path}\"") { UseShellExecute = false, RedirectStandardOutput = true })!;
                await proc.WaitForExitAsync();
            }
            Directory.Move(a, Path.Combine(b, "A"));
            await Task.Delay(2600);
            Assert.Equal("move", Assert.Single(requests).Action);
            Assert.Equal("b", requests[0].DestinationDirectoryId);
            File.Move(Path.Combine(b, "A", "X.bin"), Path.Combine(volume, "X.bin"));
            await Task.Delay(2600);
            Assert.Equal(2, requests.Count);
            Assert.Equal("bax", Assert.Single(requests[1].EntryIds));
            Assert.Equal("volume-test", requests[1].DestinationDirectoryId);
            Assert.Equal(0, bytes);
        }
        Directory.Delete(Path.Combine(dir, "Explorer"));
        Directory.Delete(dir);
    }

    [Fact]
    public async Task RemoteUpdateNeverIssuesDeleteAndStaleOverwriteNeverUploads()
    {
        var dir = Path.Combine(Path.GetTempPath(), "SkeinTest" + Guid.NewGuid().ToString("N"));
        var remote = new List<StorageEntry> { new("old", "Old.txt", "", 4, 1000, false) };
        int mutations = 0, bytes = 0;
        var conflict = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<Message.StorageListResponse> List(string id, int offset, CancellationToken ct)
        {
            StorageEntry[] items = id == "" ? [new("volume-test", "Test", "", 0, 0, true)] : remote.ToArray();
            return Task.FromResult(new Message.StorageListResponse("id", id, "", "", offset, items.Length, items));
        }
        Task Upload(string id, FileStream file, CancellationToken ct)
        {
            bytes += (int)file.Length;
            return Task.CompletedTask;
        }
        string path;
        using (var phone = await PhoneExplorer.OpenAsync(dir, "Skein test", List,
            (_, deliver, _, _) => { deliver(new MemoryStream("old!"u8.ToArray())); return Task.CompletedTask; },
            default, Upload, state => { if (state == "writeError") conflict.TrySetResult(); },
            mutate: (_, _) => { mutations++; return Task.CompletedTask; },
            stage: (id, file, _, ct) => Upload(id, file, ct)))
        {
            var volume = Assert.Single(Directory.GetDirectories(phone.Folder));
            using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "cmd.exe", $"/d /c dir /b \"{volume}\"") { UseShellExecute = false, RedirectStandardOutput = true })!;
            await proc.WaitForExitAsync();
            path = Path.Combine(volume, "Old.txt");
            Assert.True(File.Exists(path));
            remote.Clear();
            await phone.RefreshDirectoryAsync(volume, default);
            Assert.False(File.Exists(path));
            await Task.Delay(1800);
            Assert.Equal(0, mutations);
            remote.Add(new("new", "Old.txt", "", 4, 2000, false));
            await phone.RefreshDirectoryAsync(volume, default);
            Assert.Equal("old!", File.ReadAllText(path));
            remote[0] = remote[0] with { ModifiedAt = 3000 };
            File.WriteAllText(path, "edited locally");
            await conflict.Task.WaitAsync(TimeSpan.FromSeconds(8));
            await Task.Delay(TimeSpan.FromSeconds(63));
            Assert.Equal("edited locally", File.ReadAllText(path));
            Assert.Equal(0, bytes);
            Assert.Equal(0, mutations);
        }
        Assert.Equal("edited locally", File.ReadAllText(path));
        File.Delete(path);
        Directory.Delete(Path.GetDirectoryName(path)!);
        Directory.Delete(Path.GetDirectoryName(Path.GetDirectoryName(path))!);
        Directory.Delete(Path.Combine(dir, "Explorer"));
        Directory.Delete(dir);
    }

    [Fact]
    public async Task RejectedDeleteReappearsOnRefreshWithoutAnotherDelete()
    {
        var dir = Path.Combine(Path.GetTempPath(), "SkeinTest" + Guid.NewGuid().ToString("N"));
        var rejected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int deletes = 0;
        Task<Message.StorageListResponse> List(string id, int offset, CancellationToken ct)
        {
            StorageEntry item = id == "" ? new("volume-test", "Test", "", 0, 0, true)
                : new("child", "Folder", "", 0, 1000, true);
            return Task.FromResult(new Message.StorageListResponse("id", id, "", "", offset, 1, [item]));
        }
        using (var phone = await PhoneExplorer.OpenAsync(dir, "Skein test", List,
            (_, _, _, _) => throw new IOException("Unexpected hydration"), default,
            (_, _, _) => throw new IOException("Unexpected upload"),
            state => { if (state == "writeError") rejected.TrySetResult(); },
            mutate: (request, _) =>
            {
                if (request.Action == "delete") deletes++;
                throw new IOException("Rejected");
            }))
        {
            var volume = Assert.Single(Directory.GetDirectories(phone.Folder));
            using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "cmd.exe", $"/d /c dir /b \"{volume}\"") { UseShellExecute = false, RedirectStandardOutput = true })!;
            await proc.WaitForExitAsync();
            var folder = Assert.Single(Directory.GetDirectories(volume));
            Directory.Delete(folder);
            await rejected.Task.WaitAsync(TimeSpan.FromSeconds(8));
            await phone.RefreshDirectoryAsync(volume, default);
            Assert.True(Directory.Exists(folder));
            await Task.Delay(1700);
            Assert.Equal(1, deletes);
        }
        Directory.Delete(Path.Combine(dir, "Explorer"));
        Directory.Delete(dir);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DropWaitsForWriterAndRefreshDoesNotEcho(bool success)
    {
        var dir = Path.Combine(Path.GetTempPath(), "SkeinTest" + Guid.NewGuid().ToString("N"));
        var received = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0, bytes = 0;
        var remote = new List<StorageEntry>();
        Task<Message.StorageListResponse> List(string id, int offset, CancellationToken ct)
        {
            StorageEntry[] items = id == "" ? [new("volume-test", "Test", "", 0, 0, true)] : remote.ToArray();
            return Task.FromResult(new Message.StorageListResponse("id", id, "", "", offset, items.Length, items));
        }
        async Task Upload(string id, FileStream file, CancellationToken ct)
        {
            attempts++;
            Assert.Equal("volume-test", id);
            var buffer = new byte[5];
            await file.ReadExactlyAsync(buffer, ct);
            bytes += buffer.Length;
            Assert.Equal("12345"u8.ToArray(), buffer);
            if (!success) throw new IOException("No confirmation");
            remote.Add(new("new", "Drop.txt", "", 5, 500, false));
        }
        string path;
        using (var phone = await PhoneExplorer.OpenAsync(dir, "Skein test", List,
            (_, _, _, _) => throw new IOException("Unexpected hydration"), default, Upload,
            state => { if (state != "sending") received.TrySetResult(state); }))
        {
            var volume = Assert.Single(Directory.GetDirectories(phone.Folder));
            using var dirProcess = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "cmd.exe", $"/d /c dir /b \"{volume}\"") { UseShellExecute = false, RedirectStandardOutput = true })!;
            await dirProcess.WaitForExitAsync();
            path = Path.Combine(volume, "Drop.txt");
            await using (var writer = File.Create(path))
            {
                writer.Write("123"u8);
                await Task.Delay(1600);
                Assert.Equal(0, attempts);
                writer.Write("45"u8);
            }
            Assert.Equal(success ? null : "writeError", await received.Task.WaitAsync(TimeSpan.FromSeconds(8)));
            remote.Add(new("remote", "Remote.txt", "", 3, 500, false));
            var other = Path.Combine(volume, "Remote.txt");
            await phone.RefreshDirectoryAsync(volume, default);
            Assert.Equal(3, new FileInfo(other).Length);
            remote[^1] = remote[^1] with { SizeBytes = 7 };
            await phone.RefreshDirectoryAsync(volume, default);
            Assert.Equal(7, new FileInfo(other).Length);
            remote.RemoveAt(remote.Count - 1);
            await phone.RefreshDirectoryAsync(volume, default);
            Assert.False(File.Exists(other));
            await Task.Delay(1600);
            Assert.Equal(1, attempts);
            Assert.Equal(5, bytes);
        }
        if (!success)
        {
            Assert.Equal("12345", File.ReadAllText(path));
            File.Delete(path);
            Directory.Delete(Path.GetDirectoryName(path)!);
            Directory.Delete(Path.GetDirectoryName(Path.GetDirectoryName(path))!);
        }
        Directory.Delete(Path.Combine(dir, "Explorer"));
        Directory.Delete(dir);
    }

    [Fact]
    public async Task CancelsOnRouteLossAndNeverRetriesStaleRequests()
    {
        var dir = Path.Combine(Path.GetTempPath(), "SkeinTest" + Guid.NewGuid().ToString("N"));
        using var lifetime = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0, bytes = 0;
        Task<Message.StorageListResponse> List(string id, int offset, CancellationToken ct) =>
            Task.FromResult(new Message.StorageListResponse("id", id, "", "", offset, 1,
                [new StorageEntry("volume-test", "Test.bin", "", 16, 0, false)]));
        async Task Read(StorageEntry entry, Action<Stream> deliver, Action<long> progress, CancellationToken ct)
        {
            Interlocked.Increment(ref reads);
            started.SetResult();
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            bytes += 16;
            deliver(new MemoryStream(new byte[16]));
        }
        using (var phone = await PhoneExplorer.OpenAsync(dir, "Skein test", List, Read, lifetime.Token))
        {
            var file = Path.Combine(phone.Folder, "Test.bin");
            var reading = Task.Run(() => File.ReadAllBytes(file));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            lifetime.Cancel();
            await Assert.ThrowsAnyAsync<IOException>(() => reading);
            for (int i = 0; i < 3; i++)
                Assert.ThrowsAny<IOException>(() => File.ReadAllBytes(file));
            Assert.Equal(1, reads);
            Assert.Equal(0, bytes);
        }
        Directory.Delete(Path.Combine(dir, "Explorer"));
        Directory.Delete(dir);
    }

    [Fact]
    public async Task EnumeratesOnDemandAndHydratesOnlyOnce()
    {
        var dir = Path.Combine(Path.GetTempPath(), "SkeinTest" + Guid.NewGuid().ToString("N"));
        var content = new byte[8193];
        Random.Shared.NextBytes(content);
        int reads = 0, bytes = 0;
        var pages = new List<(string, int)>();
        Task<Message.StorageListResponse> List(string id, int offset, CancellationToken ct)
        {
            pages.Add((id, offset));
            StorageEntry[] items = id == "" ? [new("volume-test", "Test", "", 0, 0, true)] :
                offset == 0 ? [new("file", "Test.bin", "", content.Length, 0, false)] :
                [new("big", "Big.bin", "", 68157443, 0, false), new("bad", "..", "", 0, 0, true)];
            return Task.FromResult(new Message.StorageListResponse("id", id, "", "", offset, id == "" ? 1 : 252, items));
        }
        Task Read(StorageEntry entry, Action<Stream> deliver, Action<long> progress, CancellationToken ct)
        {
            reads++;
            bytes += (int)entry.SizeBytes;
            using var stream = new MemoryStream(entry.EntryId == "big" ? new byte[entry.SizeBytes] : content);
            deliver(stream);
            return Task.CompletedTask;
        }
        string folder;
        using (var phone = await PhoneExplorer.OpenAsync(dir, "Skein test", List, Read, default))
        {
            folder = phone.Folder;
            var volume = Assert.Single(Directory.GetDirectories(folder));
            using var dirProcess = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "cmd.exe", $"/d /c dir /b \"{volume}\"") { UseShellExecute = false, RedirectStandardOutput = true })!;
            await dirProcess.WaitForExitAsync();
            Assert.True(Directory.GetFiles(volume).Length == 2, $"pages={pages.Count}, dir={dirProcess.StandardOutput.ReadToEnd()}");
            Assert.Equal(0, reads);
            Assert.Contains(("volume-test", 250), pages);
            using (var large = File.OpenRead(Path.Combine(volume, "Big.bin")))
            {
                large.Seek(-1, SeekOrigin.End);
                Assert.Equal(0, large.ReadByte());
            }
            Assert.Equal(1, reads);
            var file = Path.Combine(volume, "Test.bin");
            Assert.Equal(content, await File.ReadAllBytesAsync(file));
            Assert.Equal(content, await File.ReadAllBytesAsync(file));
            Assert.Equal(2, reads);
            Assert.Equal(content.Length + 68157443, bytes);
        }
        Assert.False(Directory.Exists(folder));
        Directory.Delete(Path.Combine(dir, "Explorer"));
        Directory.Delete(dir);
    }
}
