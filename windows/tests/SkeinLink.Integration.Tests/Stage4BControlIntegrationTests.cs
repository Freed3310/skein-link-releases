using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using SkeinLink.Core.Control;
using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows.Control;
using SkeinLink.Platform.Windows.Input;
using SkeinLink.Platform.Windows.Security;
using SkeinLink.Transports;
using Xunit;

namespace SkeinLink.Integration.Tests;

public sealed class Stage4BControlIntegrationTests
{
    private sealed class FakeRemoteBackend : IRemoteInputBackend
    {
        public List<Win32InputNative.INPUT[]> SentBatches { get; } = [];
        public List<string> InsertedTexts { get; } = [];
        public List<int> BrightnessDeltas { get; } = [];
        public int LockCount { get; private set; }
        public int SwitchLayoutCount { get; private set; }
        public bool FailSendInputs { get; set; }
        public bool FailInsertText { get; set; }
        public bool FailLock { get; set; }

        public bool SendInputs(Win32InputNative.INPUT[] inputs)
        {
            SentBatches.Add(inputs);
            return !FailSendInputs;
        }

        public bool InsertText(string text)
        {
            if (FailInsertText) return false;
            InsertedTexts.Add(text);
            return true;
        }

        public bool AdjustBrightness(int delta)
        {
            BrightnessDeltas.Add(delta);
            return true;
        }

        public bool LockWorkStation()
        {
            LockCount++;
            return !FailLock;
        }

        public bool SwitchInputSource()
        {
            SwitchLayoutCount++;
            return true;
        }
    }

    [Fact]
    public void InputStructMatchesWindowsX64Size()
    {
        if (IntPtr.Size == 8)
        {
            Assert.Equal(40, Marshal.SizeOf<Win32InputNative.INPUT>());
            Assert.Equal(24, Marshal.SizeOf<Win32InputNative.RAWINPUTHEADER>());
            Assert.Equal(24, Marshal.SizeOf<Win32InputNative.RAWMOUSE>());
        }
    }

    [Fact]
    public void ToUnicodeExMarshalsWithoutException()
    {
        var state = new byte[256];
        var chars = new char[8];
        uint sc = Win32InputNative.MapVirtualKeyW(0x41, Win32InputNative.MAPVK_VK_TO_VSC);
        int len = Win32InputNative.ToUnicodeEx(0x41, sc, state, chars, chars.Length, 4, new IntPtr(0x04090409));
        Assert.True(len >= 0);
        if (len > 0)
        {
            Assert.Equal("a", new string(chars, 0, len));
        }
    }

    [Fact]
    public void WindowsDispatcherCoversAllActionsModifiersUnicodeScrollAndFailures()
    {
        var backend = new FakeRemoteBackend();
        var dispatcher = new WindowsRemoteControlDispatcher(backend);

        Assert.Equal("unsupported_direction", dispatcher.Dispatch(new Message.RemoteControl("1", "tap")).Error);
        Assert.Equal("unsupported_action", dispatcher.Dispatch(new Message.RemoteControl("2", "mac_nope")).Error);
        Assert.Equal("unsupported_action", dispatcher.Dispatch(new Message.RemoteControl("3", "mac_unlock")).Error);
        Assert.Equal("unsupported_key", dispatcher.Dispatch(new Message.RemoteControl("4", "mac_key", Text: "unknown_key")).Error);

        Assert.True(dispatcher.Dispatch(new Message.RemoteControl("", "mac_scroll", EndX: 5, EndY: -10)).Accepted);
        var scrollBatch = backend.SentBatches[^1];
        Assert.Equal(2, scrollBatch.Length);
        Assert.Equal(Win32InputNative.MOUSEEVENTF_WHEEL, scrollBatch[0].Union.Mouse.DwFlags);
        Assert.Equal(40, unchecked((int)scrollBatch[0].Union.Mouse.MouseData));
        Assert.Equal(Win32InputNative.MOUSEEVENTF_HWHEEL, scrollBatch[1].Union.Mouse.DwFlags);
        Assert.Equal(20, unchecked((int)scrollBatch[1].Union.Mouse.MouseData));
        Assert.All(scrollBatch, i => Assert.Equal(Win32InputNative.SkeinLinkExtraInfo, i.Union.Mouse.DwExtraInfo));

        Assert.True(dispatcher.Dispatch(new Message.RemoteControl("t1", "mac_text", Text: "Привет, World! 🚀\nline2")).Accepted);
        Assert.Equal("Привет, World! 🚀\nline2", backend.InsertedTexts[^1]);
        var built = WindowsTextInserter.BuildInputs("A\nB");
        Assert.Equal(6, built.Length);
        Assert.Equal(0x0D, built[2].Union.Keyboard.WScan == 0 ? built[2].Union.Keyboard.WVk : 0x0D);
        Assert.All(built, i => Assert.Equal(Win32InputNative.SkeinLinkExtraInfo, i.Union.Keyboard.DwExtraInfo));

        Assert.Equal("system_event_failed", dispatcher.Dispatch(new Message.RemoteControl("t2", "mac_text", Text: new string('a', 4097))).Error);

        Assert.True(dispatcher.Dispatch(new Message.RemoteControl("k1", "mac_key", StartX: 4, Text: "c")).Accepted);
        Assert.Equal(WindowsRemoteControlDispatcher.VkControl, backend.SentBatches[^1][0].Union.Keyboard.WVk);
        Assert.Equal((ushort)'C', backend.SentBatches[^1][1].Union.Keyboard.WVk);

        Assert.True(dispatcher.Dispatch(new Message.RemoteControl("k2", "mac_key", StartX: 1, Text: "s")).Accepted);
        Assert.Equal(WindowsRemoteControlDispatcher.VkLeftWin, backend.SentBatches[^1][0].Union.Keyboard.WVk);

        Assert.True(dispatcher.Dispatch(new Message.RemoteControl("g1", "mac_mission_control")).Accepted);
        Assert.True(dispatcher.Dispatch(new Message.RemoteControl("g2", "mac_app_expose")).Accepted);
        Assert.True(dispatcher.Dispatch(new Message.RemoteControl("g3", "mac_space_left")).Accepted);
        Assert.True(dispatcher.Dispatch(new Message.RemoteControl("g4", "mac_space_right")).Accepted);
        Assert.True(dispatcher.Dispatch(new Message.RemoteControl("g5", "mac_show_desktop")).Accepted);
        Assert.True(dispatcher.Dispatch(new Message.RemoteControl("b1", "mac_brightness_up")).Accepted);
        Assert.True(dispatcher.Dispatch(new Message.RemoteControl("b2", "mac_brightness_down")).Accepted);
        Assert.Equal([10, -10], backend.BrightnessDeltas);

        Assert.True(dispatcher.Dispatch(new Message.RemoteControl("m1", "mac_pointer_down")).Accepted);
        Assert.True(dispatcher.Dispatch(new Message.RemoteControl("m2", "mac_right_down")).Accepted);
        dispatcher.ReleaseHeldInput();
        var rel = backend.SentBatches[^1];
        Assert.Equal(2, rel.Length);
        Assert.Equal(Win32InputNative.MOUSEEVENTF_LEFTUP, rel[0].Union.Mouse.DwFlags);
        Assert.Equal(Win32InputNative.MOUSEEVENTF_RIGHTUP, rel[1].Union.Mouse.DwFlags);

        backend.FailSendInputs = true;
        int beforeFail = backend.SentBatches.Count;
        var failedChord = dispatcher.Dispatch(new Message.RemoteControl("f1", "mac_key", StartX: 4, Text: "v"));
        Assert.False(failedChord.Accepted);
        Assert.Equal("system_event_failed", failedChord.Error);
        Assert.Equal(beforeFail + 2, backend.SentBatches.Count);

        backend.FailSendInputs = false;
        Assert.True(dispatcher.Dispatch(new Message.RemoteControl("l1", "mac_lock")).Accepted);
        Assert.Equal(1, backend.LockCount);
        backend.FailLock = true;
        Assert.Equal("system_event_failed", dispatcher.Dispatch(new Message.RemoteControl("l2", "mac_lock")).Error);
    }

    [Fact]
    public void WireCodecRoundTripsAllRemoteControlCommands()
    {
        var messages = new Message[]
        {
            new Message.RemoteControl("r1", "mac_key", StartX: 4, Text: "c"),
            new Message.RemoteControl("", "mac_pointer_move", EndX: 12, EndY: -8),
            new Message.RemoteControl("u1", "uc_enter", StartX: 0, StartY: 5000),
            new Message.RemoteControl("", "uc_swipe", StartX: 100, StartY: 200, EndX: 500, EndY: 800, DurationMs: 180),
            new Message.RemoteControl("", "uc_text", Text: "Тест Unicode ✓"),
            new Message.RemoteControlResult("u1", false, "android_locked")
        };

        foreach (var msg in messages)
        {
            var bytes = MessageCodec.Encode(msg);
            var decoded = MessageCodec.Decode(bytes);
            Assert.Equal(msg.SerialName, decoded.SerialName);
        }
    }

    private sealed class FakeHostRemoteDispatcher : IRemoteControlDispatcher
    {
        private readonly object _lock = new();
        public List<Message.RemoteControl> Dispatched { get; } = [];
        public int ReleaseHeldCount { get; private set; }
        public Func<Message.RemoteControl, RemoteControlResult>? Handler { get; set; }

        public RemoteControlResult Dispatch(Message.RemoteControl command)
        {
            lock (_lock) Dispatched.Add(command);
            return Handler?.Invoke(command) ?? RemoteControlResult.AcceptedOk;
        }

        public void ReleaseHeldInput()
        {
            lock (_lock) ReleaseHeldCount++;
        }
    }

    private sealed class FakeUniversalControlPlatform : IUniversalControlPlatform
    {
        public event Action<UcPlatformEvent>? EventReceived;
        public event Action<bool, string?>? HookAvailabilityChanged;
        public List<DisplayMonitorRect> Monitors { get; } = [new(0, 0, 1920, 1080, 96, 96)];
        public int EnterCaptureCount { get; private set; }
        public int ReleaseCaptureCount { get; private set; }
        public int ForceReleaseCount { get; private set; }
        public bool MonitoringActive { get; private set; }

        public IReadOnlyList<DisplayMonitorRect> GetMonitors() => Monitors;
        public void SetMonitoringActive(bool active) => MonitoringActive = active;
        public void SetExitShortcut(UniversalControlExitShortcut shortcut) { }
        public void SetHintText(string hintText) { }
        public void BeginShortcutRecording(Action<uint, bool, bool, bool, bool> onCaptured, Action onCancelled) { }
        public void EndShortcutRecording() { }
        public void EnterCapture(DisplayMonitorRect monitor, UniversalControlPhoneSide side) => EnterCaptureCount++;
        public void ReleaseCapture(DisplayMonitorRect monitor, UniversalControlPhoneSide side, int returnAndroidY) => ReleaseCaptureCount++;
        public void ForceReleaseLocalCapture() => ForceReleaseCount++;
        public void RaiseEvent(UcPlatformEvent evt) => EventReceived?.Invoke(evt);
        public void RaiseHookAvailability(bool ok, string? err = null) => HookAvailabilityChanged?.Invoke(ok, err);
        public void Dispose() { }
    }

    [Fact]
    public async Task HostLoopbackMtlsHandlesReplayGuardAccessControlAndUniversalControlLifecycle()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"slw_4b_ctrl_{Guid.NewGuid():N}");
        using var androidCert = WindowsTlsIdentity.CreateEphemeralForTest("CN=ControlTestAndroid");
        var androidBleKey = Enumerable.Range(30, 32).Select(i => (byte)i).ToArray();
        var fakeDispatcher = new FakeHostRemoteDispatcher();
        var fakeUc = new FakeUniversalControlPlatform();

        using var host = new SkeinLinkHost(
            tempDir,
            remoteControlDispatcher: fakeDispatcher,
            universalControlPlatform: fakeUc);
        try
        {
            await host.StartAsync(lanPort: 0, peerCheckPort: 0, enableMdns: false);
            var payload = host.CurrentPairingPayload!;
            var nonce = HexColon.Decode(payload.PairingNonce);
            var expectedMacBleKey = HexColon.Decode(payload.MacBleStaticKey!);
            var expectedServerFp = HexColon.Decode(payload.MacCertFingerprint);

            await PairStageAsync(host.PeerCheckPort, androidCert.Certificate, expectedServerFp, nonce, androidBleKey, expectedMacBleKey);
            host.ConfirmPendingPairing();
            await PairStageAsync(host.PeerCheckPort, androidCert.Certificate, expectedServerFp, nonce, androidBleKey, expectedMacBleKey);

            using var lanTcp = new TcpClient();
            await lanTcp.ConnectAsync("127.0.0.1", host.LanPort);
            using var lanSsl = new SslStream(lanTcp.GetStream(), false);
            await lanSsl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "localhost",
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ClientCertificates = new X509CertificateCollection { androidCert.Certificate },
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                ApplicationProtocols = [new SslApplicationProtocol(LanPeerCheck.ActivationProtocol)],
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                    cert is not null && Fingerprint.Sha256(new X509Certificate2(cert).RawData).AsSpan().SequenceEqual(expectedServerFp)
            });

            var hello = await Framing.ReadFrameAsync(lanSsl);
            Assert.NotNull(hello);
            var challenge = hello!.AsSpan(2 + hello[1], 32).ToArray();
            var activate = new byte[73];
            activate[0] = 7;
            challenge.CopyTo(activate.AsSpan(1, 32));
            nonce.CopyTo(activate.AsSpan(33, 32));
            BinaryPrimitives.WriteUInt64BigEndian(activate.AsSpan(65, 8), 1UL);
            await Framing.WriteFrameAsync(lanSsl, activate);
            await Framing.WriteFrameAsync(lanSsl, MessageCodec.Encode(new Message.SyncSettings(20, true, true, [], 100, "android-ctrl")));
            _ = await Framing.ReadFrameAsync(lanSsl);

            await WaitUntilAsync(() => host.IsConnected, TimeSpan.FromSeconds(5));

            var receivedOnAndroid = new List<Message>();
            using var readCts = new CancellationTokenSource();
            var readerTask = Task.Run(async () =>
            {
                try
                {
                    while (!readCts.IsCancellationRequested)
                    {
                        var frame = await Framing.ReadFrameAsync(lanSsl);
                        if (frame is null) break;
                        var msg = MessageCodec.Decode(frame);
                        lock (receivedOnAndroid) receivedOnAndroid.Add(msg);
                    }
                }
                catch { }
            });

            var started = new ManualResetEventSlim(false);
            var release = new ManualResetEventSlim(false);
            fakeDispatcher.Handler = cmd =>
            {
                if (cmd.RequestId == "dup-1")
                {
                    started.Set();
                    release.Wait(TimeSpan.FromSeconds(2));
                }
                return RemoteControlResult.AcceptedOk;
            };
            await Framing.WriteFrameAsync(lanSsl, MessageCodec.Encode(new Message.RemoteControl("dup-1", "mac_left_click")));
            Assert.True(started.Wait(TimeSpan.FromSeconds(3)));
            await Framing.WriteFrameAsync(lanSsl, MessageCodec.Encode(new Message.RemoteControl("dup-1", "mac_left_click")));
            await Task.Delay(50);
            release.Set();

            await WaitUntilAsync(() =>
            {
                lock (receivedOnAndroid)
                    return receivedOnAndroid.OfType<Message.RemoteControlResult>().Count(r => r.RequestId == "dup-1") == 2;
            }, TimeSpan.FromSeconds(5));
            Assert.Single(fakeDispatcher.Dispatched, c => c.RequestId == "dup-1");

            host.SetRemoteControlFromAndroidEnabled(false);
            await Framing.WriteFrameAsync(lanSsl, MessageCodec.Encode(new Message.RemoteControl("dis-1", "mac_left_click")));
            await WaitUntilAsync(() =>
            {
                lock (receivedOnAndroid)
                    return receivedOnAndroid.OfType<Message.RemoteControlResult>().Any(r => r.RequestId == "dis-1" && r.Error == "remote_control_disabled");
            }, TimeSpan.FromSeconds(5));
            Assert.DoesNotContain(fakeDispatcher.Dispatched, c => c.RequestId == "dis-1");
            host.SetRemoteControlFromAndroidEnabled(true);

            int dispatchedBefore = fakeDispatcher.Dispatched.Count;
            await Framing.WriteFrameAsync(lanSsl, MessageCodec.Encode(new Message.RemoteControl("bad-dir", "uc_enter")));
            await WaitUntilAsync(() =>
            {
                lock (receivedOnAndroid)
                    return receivedOnAndroid.OfType<Message.RemoteControlResult>().Any(r => r.RequestId == "bad-dir" && r.Error == "unsupported_direction");
            }, TimeSpan.FromSeconds(5));
            await Framing.WriteFrameAsync(lanSsl, MessageCodec.Encode(new Message.RemoteControlResult("stale-uc", true)));
            await Task.Delay(50);
            Assert.Equal(dispatchedBefore, fakeDispatcher.Dispatched.Count);
            Assert.Equal(0, fakeUc.EnterCaptureCount);

            host.SetUniversalControlPhoneSide(UniversalControlPhoneSide.Right);
            host.SetUniversalControlEnabled(true);
            await WaitUntilAsync(() => fakeUc.MonitoringActive, TimeSpan.FromSeconds(3));

            fakeUc.RaiseEvent(new UcPlatformEvent(UcPlatformEventKind.EdgeMove, X: 1919, Y: 540, DeltaX: 30));
            Message.RemoteControl? enterMsg = null;
            try
            {
                await WaitUntilAsync(() =>
                {
                    lock (receivedOnAndroid)
                        enterMsg = receivedOnAndroid.OfType<Message.RemoteControl>().FirstOrDefault(m => m.Action == "uc_enter");
                    return enterMsg is not null;
                }, TimeSpan.FromSeconds(5));
            }
            catch (TimeoutException)
            {
                string seen;
                lock (receivedOnAndroid) seen = string.Join(", ", receivedOnAndroid.Select(m => m.SerialName + (m is Message.RemoteControl rc ? ":" + rc.Action : "")));
                var st = host.UniversalControlState;
                Assert.Fail($"uc_enter timeout. state={{enabled={st.Enabled}, side={st.PhoneSide}, conn={st.PeerConnected}, phase={st.Phase}, err={st.LastError}, hook={st.HookAvailable}}}, active={host.ActiveTransportId}, seen=[{seen}]");
            }
            Assert.Equal(0, fakeUc.EnterCaptureCount);
            Assert.Equal(UniversalControlPhase.Activating, host.UniversalControlState.Phase);

            await Framing.WriteFrameAsync(lanSsl, MessageCodec.Encode(new Message.RemoteControlResult(enterMsg!.RequestId, true)));
            await WaitUntilAsync(() => fakeUc.EnterCaptureCount == 1, TimeSpan.FromSeconds(5));
            Assert.Equal(UniversalControlPhase.Active, host.UniversalControlState.Phase);

            fakeUc.RaiseEvent(new UcPlatformEvent(UcPlatformEventKind.ActivePointerDelta, DeltaX: 4, DeltaY: 2));
            fakeUc.RaiseEvent(new UcPlatformEvent(UcPlatformEventKind.LeftDown));
            fakeUc.RaiseEvent(new UcPlatformEvent(UcPlatformEventKind.LeftUp));
            await WaitUntilAsync(() =>
            {
                lock (receivedOnAndroid)
                    return receivedOnAndroid.OfType<Message.RemoteControl>().Any(m => m.Action == "uc_tap");
            }, TimeSpan.FromSeconds(5));

            fakeUc.RaiseEvent(new UcPlatformEvent(UcPlatformEventKind.EmergencyExit));
            await WaitUntilAsync(() =>
            {
                lock (receivedOnAndroid)
                    return receivedOnAndroid.OfType<Message.RemoteControl>().Any(m => m.Action == "uc_exit");
            }, TimeSpan.FromSeconds(5));
            Assert.True(fakeUc.ReleaseCaptureCount >= 1);
            Assert.Equal(UniversalControlPhase.Idle, host.UniversalControlState.Phase);

            readCts.Cancel();
            lanSsl.Dispose();
            lanTcp.Dispose();
            await readerTask;
        }
        finally
        {
            await host.StopAsync();
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    private static async Task PairStageAsync(
        int port, X509Certificate2 androidCert, byte[] expectedServerFp, byte[] nonce, byte[] androidBleKey, byte[] expectedMacBleKey)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", port);
        using var ssl = new SslStream(tcp.GetStream(), false, (_, cert, _, _) =>
            cert is not null && Fingerprint.Sha256(new X509Certificate2(cert).RawData).AsSpan().SequenceEqual(expectedServerFp));
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "localhost",
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            ClientCertificates = new X509CertificateCollection { androidCert },
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            ApplicationProtocols = [new SslApplicationProtocol(LanPeerCheck.ApplicationProtocol)]
        });
        var hello = await Framing.ReadFrameAsync(ssl);
        Assert.NotNull(hello);
        var challenge = hello!.AsSpan(2 + hello[1], 32).ToArray();
        var prepare = new byte[1 + 32 + 96];
        prepare[0] = 4;
        challenge.CopyTo(prepare.AsSpan(1, 32));
        nonce.CopyTo(prepare.AsSpan(33, 32));
        androidBleKey.CopyTo(prepare.AsSpan(65, 32));
        expectedMacBleKey.CopyTo(prepare.AsSpan(97, 32));
        await Framing.WriteFrameAsync(ssl, prepare);
        _ = await Framing.ReadFrameAsync(ssl);
    }

    private static async Task WaitUntilAsync(Func<bool> cond, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (!cond())
        {
            if (sw.Elapsed > timeout) throw new TimeoutException();
            await Task.Delay(25);
        }
    }
}
