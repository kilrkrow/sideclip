using System.IO;
using System.Text;
using System.Windows.Threading;
using Sideclip.History;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]
namespace Sideclip.Tests;

/// <summary>
/// Tests that secrets are never written to history.json regardless of TTL state.
/// Each test runs on a dedicated STA thread (required for Dispatcher) with an
/// isolated temp directory so the developer's real history is never touched.
/// </summary>
public class ClipHistoryStoreTests
{
    // Helpers

    private static string SetupTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "SideclipTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable("SIDECLIP_DATA_DIR", dir);
        return dir;
    }

    private static void CleanupTempDir(string dir)
    {
        Environment.SetEnvironmentVariable("SIDECLIP_DATA_DIR", null);
        try { Directory.Delete(dir, recursive: true); } catch { }
    }

    private static ClipHistoryStore MakeStore(bool ttlEnabled = true)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        return new ClipHistoryStore(dispatcher, _ => { }, TimeSpan.FromSeconds(30), ttlEnabled);
    }

    private static string HistoryJson(string dir)
    {
        var path = Path.Combine(dir, "history.json");
        return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : string.Empty;
    }

    private static void RunSta(Action test)
    {
        Exception? ex = null;
        var t = new Thread(() =>
        {
            try { test(); }
            catch (Exception e) { ex = e; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (ex is not null)
            throw new Xunit.Sdk.XunitException("STA test failed: " + ex);
    }

    // Test 1: Secret with TTL on is not persisted.
    [Fact]
    public void Secret_TtlOn_NotWrittenToDisk() => RunSta(() =>
    {
        var dir = SetupTempDir();
        try
        {
            using var store = MakeStore(ttlEnabled: true);
            store.Add("s3cret-Pa55!", isSecret: true, "test.exe");
            var json = HistoryJson(dir);
            Assert.DoesNotContain("s3cret-Pa55!", json);
        }
        finally { CleanupTempDir(dir); }
    });

    // Test 2: Disabling TTL leaves IsSecret true and keeps secrets off disk.
    [Fact]
    public void Secret_TtlDisabled_StaysSecretAndNotWrittenToDisk() => RunSta(() =>
    {
        var dir = SetupTempDir();
        try
        {
            using var store = MakeStore(ttlEnabled: true);
            var entry = store.Add("s3cret-Pa55!", isSecret: true, "test.exe");

            store.SetTtl(TimeSpan.FromSeconds(30), enabled: false);

            Assert.True(entry.IsSecret);
            Assert.Null(entry.TryGetNonSecretText()); // persist guard still returns null for secrets
            Assert.NotNull(entry.TryGetText());       // but text is readable for picker display
            var json = HistoryJson(dir);
            Assert.DoesNotContain("s3cret-Pa55!", json);
        }
        finally { CleanupTempDir(dir); }
    });

    // Test 3: New secret added while TTL is off is still not persisted.
    [Fact]
    public void Secret_AddedWhileTtlOff_NotWrittenToDisk() => RunSta(() =>
    {
        var dir = SetupTempDir();
        try
        {
            using var store = MakeStore(ttlEnabled: true);
            store.SetTtl(TimeSpan.FromSeconds(30), enabled: false);
            store.Add("another-Pa55!", isSecret: true, "test.exe");

            var json = HistoryJson(dir);
            Assert.DoesNotContain("another-Pa55!", json);
        }
        finally { CleanupTempDir(dir); }
    });

    // Test 4: Re-enabling TTL still keeps secrets off disk.
    [Fact]
    public void Secret_TtlReEnabled_StillNotWrittenToDisk() => RunSta(() =>
    {
        var dir = SetupTempDir();
        try
        {
            using var store = MakeStore(ttlEnabled: true);
            store.Add("s3cret-Pa55!", isSecret: true, "test.exe");
            store.SetTtl(TimeSpan.FromSeconds(30), enabled: false);
            store.SetTtl(TimeSpan.FromSeconds(30), enabled: true);

            var json = HistoryJson(dir);
            Assert.DoesNotContain("s3cret-Pa55!", json);
        }
        finally { CleanupTempDir(dir); }
    });

    // Test 5: Non-secret is persisted after TTL is disabled.
    [Fact]
    public void NonSecret_TtlDisabled_IsWrittenToDisk() => RunSta(() =>
    {
        var dir = SetupTempDir();
        try
        {
            using var store = MakeStore(ttlEnabled: true);
            store.Add("https://example.com/x", isSecret: false, "chrome.exe");
            store.SetTtl(TimeSpan.FromSeconds(30), enabled: false);

            var json = HistoryJson(dir);
            Assert.Contains("https://example.com/x", json);
        }
        finally { CleanupTempDir(dir); }
    });

    // ---- Pinning (issue 5) ----

    private static string[] Texts(ClipHistoryStore store) =>
        store.PickerEntries().Select(entry => entry.TryGetText() ?? "<image>").ToArray();

    private static ClipEntry Find(ClipHistoryStore store, string text) =>
        store.PickerEntries().Single(entry => entry.TryGetText() == text);

    [Fact]
    public void Pin_SurvivesSaveAndReload() => RunSta(() =>
    {
        var dir = SetupTempDir();
        try
        {
            using (var store = MakeStore())
            {
                store.Add("one", isSecret: false, "a.exe");
                var two = store.Add("two", isSecret: false, "a.exe");
                store.Add("three", isSecret: false, "a.exe");
                Assert.True(store.SetPinned(two, true));
            }
            Assert.Contains("\"Pinned\": true", HistoryJson(dir));

            using var reloaded = MakeStore();
            Assert.Equal(new[] { "three", "two", "one" }, Texts(reloaded));
            Assert.True(Find(reloaded, "two").IsPinned);
            Assert.False(Find(reloaded, "one").IsPinned);
            Assert.False(Find(reloaded, "three").IsPinned);
        }
        finally { CleanupTempDir(dir); }
    });

    [Fact]
    public void Unpin_IsSavedToo() => RunSta(() =>
    {
        var dir = SetupTempDir();
        try
        {
            using (var store = MakeStore())
            {
                var entry = store.Add("note", isSecret: false, "a.exe");
                store.SetPinned(entry, true);
                store.SetPinned(entry, false);
            }
            using var reloaded = MakeStore();
            Assert.False(Find(reloaded, "note").IsPinned);
        }
        finally { CleanupTempDir(dir); }
    });

    [Fact]
    public void OldHistoryFileWithoutPinned_LoadsEveryClipUnpinned() => RunSta(() =>
    {
        var dir = SetupTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "history.json"),
                "[{\"Text\":\"older\",\"ImageFile\":null,\"Owner\":\"a.exe\",\"CopiedAt\":\"2026-01-01T00:00:00Z\"},"
                + "{\"Text\":\"oldest\",\"ImageFile\":null,\"Owner\":\"a.exe\",\"CopiedAt\":\"2025-01-01T00:00:00Z\"}]");
            using var store = MakeStore();
            Assert.Equal(new[] { "older", "oldest" }, Texts(store));
            Assert.All(store.PickerEntries(), entry => Assert.False(entry.IsPinned));
        }
        finally { CleanupTempDir(dir); }
    });

    [Fact]
    public void Trim_NeverRemovesPinned_AndTrimsUnpinnedOldestFirst() => RunSta(() =>
    {
        var dir = SetupTempDir();
        try
        {
            using var store = MakeStore();
            var keep = store.Add("pinned-oldest", isSecret: false, "a.exe");
            store.SetPinned(keep, true);
            for (var i = 0; i < ClipHistoryStore.MaxEntries + 5; i++)
                store.Add("u-" + i, isSecret: false, "a.exe");

            var texts = Texts(store);
            Assert.Contains("pinned-oldest", texts);
            Assert.True(keep.HasPayload);
            // The pinned clip does not count toward the cap: 500 unpinned remain.
            Assert.Equal(ClipHistoryStore.MaxEntries + 1, texts.Length);
            Assert.DoesNotContain("u-0", texts);
            Assert.DoesNotContain("u-4", texts);
            Assert.Contains("u-5", texts);
            Assert.Contains("u-" + (ClipHistoryStore.MaxEntries + 4), texts);
        }
        finally { CleanupTempDir(dir); }
    });

    [Fact]
    public void Trim_AllowsMorePinnedThanTheCap() => RunSta(() =>
    {
        var dir = SetupTempDir();
        try
        {
            var records = Enumerable.Range(0, ClipHistoryStore.MaxEntries + 10)
                .Select(i => "{\"Text\":\"p-" + i + "\",\"Owner\":\"a.exe\",\"CopiedAt\":\"2026-01-01T00:00:00Z\",\"Pinned\":true}");
            File.WriteAllText(Path.Combine(dir, "history.json"), "[" + string.Join(",", records) + "]");
            using var store = MakeStore();
            store.Add("fresh", isSecret: false, "a.exe");
            Assert.Equal(ClipHistoryStore.MaxEntries + 11, store.PickerEntries().Count());
            Assert.Equal(ClipHistoryStore.MaxEntries + 10, store.PickerEntries().Count(entry => entry.IsPinned));
        }
        finally { CleanupTempDir(dir); }
    });

    [Fact]
    public void ClearHistory_SparesPinned_WipesSecrets_AndKeepsPinnedOnDisk() => RunSta(() =>
    {
        var dir = SetupTempDir();
        try
        {
            using (var store = MakeStore())
            {
                var pinned = store.Add("keep-me", isSecret: false, "a.exe");
                store.Add("drop-me", isSecret: false, "a.exe");
                var secret = store.Add("s3cret-Pa55!", isSecret: true, "a.exe");
                store.SetPinned(pinned, true);

                store.ClearHistory();

                Assert.Equal(new[] { "keep-me" }, Texts(store));
                Assert.True(pinned.IsPinned);
                Assert.Null(secret.TryGetText());
                Assert.False(store.IsPickerSource(secret));
            }
            var json = HistoryJson(dir);
            Assert.Contains("keep-me", json);
            Assert.DoesNotContain("drop-me", json);
            using var reloaded = MakeStore();
            Assert.Equal(new[] { "keep-me" }, Texts(reloaded));
            Assert.True(Find(reloaded, "keep-me").IsPinned);
        }
        finally { CleanupTempDir(dir); }
    });

    [Fact]
    public void ClearHistory_WithNothingPinned_ClearsEverything() => RunSta(() =>
    {
        var dir = SetupTempDir();
        try
        {
            using var store = MakeStore();
            store.Add("a", isSecret: false, "a.exe");
            store.Add("s", isSecret: true, "a.exe");
            store.ClearHistory();
            Assert.Empty(store.PickerEntries());
        }
        finally { CleanupTempDir(dir); }
    });

    [Fact]
    public void Secret_CannotBePinned() => RunSta(() =>
    {
        var dir = SetupTempDir();
        try
        {
            using var store = MakeStore();
            var secret = store.Add("s3cret-Pa55!", isSecret: true, "a.exe");
            Assert.False(store.SetPinned(secret, true));
            Assert.False(secret.IsPinned);
            secret.IsPinned = true;
            Assert.False(secret.IsPinned);
            Assert.DoesNotContain("s3cret-Pa55!", HistoryJson(dir));
            Assert.DoesNotContain("\"Pinned\": true", HistoryJson(dir));
        }
        finally { CleanupTempDir(dir); }
    });

    [Fact]
    public void RemoveEntry_RefusesPinnedUntilConfirmed() => RunSta(() =>
    {
        var dir = SetupTempDir();
        try
        {
            using var store = MakeStore();
            var pinned = store.Add("pinned", isSecret: false, "a.exe");
            var plain = store.Add("plain", isSecret: false, "a.exe");
            store.SetPinned(pinned, true);

            Assert.True(store.RemoveEntry(plain));
            Assert.False(store.RemoveEntry(pinned));
            Assert.Equal(new[] { "pinned" }, Texts(store));
            Assert.True(store.RemoveEntry(pinned, confirmedPinnedDelete: true));
            Assert.Empty(store.PickerEntries());
            Assert.DoesNotContain("pinned", HistoryJson(dir));
        }
        finally { CleanupTempDir(dir); }
    });

    [Fact]
    public void ClearNonSecrets_And_ClearAll_KeepTheirOldMeaning() => RunSta(() =>
    {
        var dir = SetupTempDir();
        try
        {
            using var store = MakeStore();
            var pinned = store.Add("pinned", isSecret: false, "a.exe");
            store.SetPinned(pinned, true);
            store.Add("s", isSecret: true, "a.exe");
            store.ClearNonSecrets();
            Assert.DoesNotContain(store.PickerEntries(), entry => !entry.IsSecret);
            store.ClearAll();
            Assert.Empty(store.PickerEntries());
        }
        finally { CleanupTempDir(dir); }
    });

    [Fact]
    public void PinnedImage_FileSurvivesPersistCleanup_AndReloads() => RunSta(() =>
    {
        var dir = SetupTempDir();
        try
        {
            var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };
            var other = new byte[] { 0x89, 0x50, 0x4E, 0x47, 9, 9, 9 };
            using (var store = MakeStore())
            {
                var kept = store.Add("", isSecret: false, "a.exe", png);
                Thread.Sleep(10); // image file names carry the copy time in ms
                store.Add("", isSecret: false, "a.exe", other);
                store.SetPinned(kept, true);
                Assert.Equal(2, Directory.GetFiles(Path.Combine(dir, "images"), "*.png").Length);

                store.ClearHistory();       // persist cleanup deletes files nobody keeps
                store.Add("later text", isSecret: false, "a.exe"); // and another persist

                var files = Directory.GetFiles(Path.Combine(dir, "images"), "*.png");
                Assert.Single(files);
                Assert.Equal(png, File.ReadAllBytes(files[0]));
            }
            using var reloaded = MakeStore();
            var image = reloaded.PickerEntries().Single(entry => entry.IsImage);
            Assert.True(image.IsPinned);
            Assert.Equal(png, image.ImagePng);
        }
        finally { CleanupTempDir(dir); }
    });
}
