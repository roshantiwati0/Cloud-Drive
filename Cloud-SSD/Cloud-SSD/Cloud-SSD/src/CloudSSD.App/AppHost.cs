using System.Collections.Concurrent;
using CloudSSD.Cache;
using CloudSSD.Core;
using CloudSSD.Diagnostics;
using CloudSSD.Games;
using CloudSSD.Mount;
using CloudSSD.Streaming;
using CloudSSD.Streaming.GameAware;
using Microsoft.Extensions.Logging;

namespace CloudSSD.App;

/// <summary>
/// The Cloud-SSD application service: owns settings, rclone, mounts, the prediction engine, the game library and
/// metrics, and wires real telemetry from rclone into the engine. UI and CLI are thin layers over this class.
/// </summary>
public sealed class AppHost : IAsyncDisposable
{
    private readonly ILogger _log;
    private readonly ConcurrentDictionary<string, string> _remoteTypes = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (NamedPipeTelemetryServer Server, GameAwareController Controller)> _gameAware = new();
    private readonly SemaphoreSlim _syncDrivesGate = new(1, 1);
    private readonly CancellationTokenSource _shutdownCts = new();
    private volatile bool _diskPressure;
    private Timer? _diskTimer;
    private FileStream? _instanceLock;
    private bool _respawnEngineOnDispose;
    private bool _updatingInProgress;

    private AppHost(AppPaths paths)
    {
        Paths = paths;
        SettingsStore = new JsonSettingsStore(paths.SettingsFile);
        Settings = SettingsStore.Load();
        LogSink = new MemoryLogSink();
        LogProvider = new AppLoggerProvider(paths.LogDirectory, LogSink);
        LoggerFactory = Microsoft.Extensions.Logging.LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Information).AddProvider(LogProvider));
        _log = LoggerFactory.CreateLogger<AppHost>();
        RcloneConfig = new RcloneConfigService(paths, LoggerFactory.CreateLogger<RcloneConfigService>());
        Drive = new GoogleDriveConnector(RcloneConfig, LoggerFactory.CreateLogger<GoogleDriveConnector>());
        OneDrive = new OneDriveConnector(RcloneConfig, LoggerFactory.CreateLogger<OneDriveConnector>());
        WebDav = new WebDavConnector(RcloneConfig, LoggerFactory.CreateLogger<WebDavConnector>());
        S3 = new S3Connector(RcloneConfig, LoggerFactory.CreateLogger<S3Connector>());
        Mounts = new RcloneMountService(paths, RcloneConfig, LoggerFactory.CreateLogger<RcloneMountService>());
        Profiles = new ProfileStore(paths.DatabaseFile);
        Library = new GameLibrary(paths.DatabaseFile);
        SaveBackups = new SaveBackupService(paths.DataRoot, LoggerFactory.CreateLogger<SaveBackupService>());
        CacheIndex = new CacheIndex();
        ApiKeys = new ApiKeyStore(Path.Combine(paths.DataRoot, "api-keys.json"));
        Workspace = new WorkspaceMetaStore(paths.DataRoot);
        MobileBridge = new LocalMobileBridgeService(this, LoggerFactory.CreateLogger<LocalMobileBridgeService>());
        Offloader = new SmartStorageOffloaderService(this, LoggerFactory.CreateLogger<SmartStorageOffloaderService>());
        AppMover = new AppMover(this, LoggerFactory.CreateLogger<AppMover>());
        Mirror = new Mirror.DeviceMirrorService(this, LoggerFactory.CreateLogger<Mirror.DeviceMirrorService>());
        Hybrid = new Hybrid.HybridDriveService(this, LoggerFactory.CreateLogger<Hybrid.HybridDriveService>());
        Space = new SpaceService(this);
        Gemini = new Gemini.GeminiService(this, LoggerFactory.CreateLogger<Gemini.GeminiService>());
        // A key an older build saved as plain text is encrypted for this Windows user from here on.
        if (Gemini.MigratePlainKey()) SettingsStore.Save(Settings);
        GeminiStore = new Gemini.GeminiChatStore(paths.DatabaseFile);
        GeminiChat = new Gemini.GeminiChatService(this, LoggerFactory.CreateLogger<Gemini.GeminiChatService>());
        GeminiScheduler = new Gemini.GeminiSchedulerService(this, LoggerFactory.CreateLogger<Gemini.GeminiSchedulerService>());
        Repair = new DependencyRepairService(paths, LoggerFactory.CreateLogger<DependencyRepairService>());
        Updater = new GitHubUpdateService(this, LoggerFactory.CreateLogger<GitHubUpdateService>());
        Engine = new StreamingEngine(Settings.Streaming, Settings.Network, Profiles,
            new MountReadExecutor(id => Mounts.Get(id) is { State: MountState.Mounted } s ? s.Root : null, id => Mounts.Get(id)?.Attribution),
            FileSize, _ => !_diskPressure, CacheIndex.IsCached, LoggerFactory.CreateLogger<StreamingEngine>());
        Launcher = new GameLauncher(paths.DiagnosticsDirectory);
        Preparer = new GamePreparer(Engine, Profiles, RcloneConfig, CacheIndex);
        Installer = new FullLocalInstaller(RcloneConfig);
        Metrics = new MetricsCollector(this);
        Pins = new PinKeeper(PinnedTargets);

        Archives = new ArchiveWarmer(
            id => Mounts.Get(id) is { State: MountState.Mounted } s ? s.Root : null, id => Mounts.Get(id)?.Attribution,
            // Never while a game runs (its reads come first) or while the cache disk is short of space - and not
            // while the provider is refusing requests: fetching ahead for a folder of 20 archives is 40 requests,
            // each refusal makes rclone sleep longer (up to 16 s), and the file the user just double-clicked waits
            // behind all of them (measured: a file took 85 s only to open while this was fetching for its folder).
            () => _diskPressure || CurrentLaunch is { State: LaunchState.Running } || Mounts.RateLimitedWithin(ArchiveWarmer.QuietAfterRateLimit),
            LoggerFactory.CreateLogger<ArchiveWarmer>());
        Mounts.DirectoryListed += Archives.OnDirectoryListed;
        ExplorerFolders = new ExplorerFolderWatcher(OnExplorerFolder, LoggerFactory.CreateLogger<ExplorerFolderWatcher>());
        Speed = new SpeedGuard(this, LoggerFactory.CreateLogger<SpeedGuard>());
        Mounts.ReadObserved += Engine.OnAccess;
        Mounts.LookupObserved += (mount, path, off, present, pre) => Engine.OnLookup(mount, path, off, present, pre);
        Mounts.StatusChanged += s =>
        {
            _log.LogInformation("Mount {Id}: {State} {Message}", s.MountId, s.State, s.Message);
            if (s.State is MountState.Stopped or MountState.Failed)
            {
                CacheIndex.Unregister(s.MountId);
                // rclone may have evicted or lost data while the mount was down; forget what we believed was cached.
                Engine.Queue.ForgetCached(k => k.Mount == s.MountId);
            }
            StateChanged?.Invoke();
        };
        Engine.ApplicationBlockRead += (session, block) =>
        {
            if (_gameAware.TryGetValue(session.GameId, out var ga)) ga.Controller.OnApplicationRead(block);
        };
    }

    public AppPaths Paths { get; }
    public ISettingsStore SettingsStore { get; }
    public AppSettings Settings { get; private set; }

    /// <summary>Reloads settings from disk after a backup restore and notifies UI subscribers.</summary>
    public void ReloadSettingsFromDisk()
    {
        Settings = SettingsStore.Load();
        StateChanged?.Invoke();
    }
    public MemoryLogSink LogSink { get; }
    public AppLoggerProvider LogProvider { get; }
    public ILoggerFactory LoggerFactory { get; }
    public RcloneInfo? Rclone { get; private set; }
    public RcloneConfigService RcloneConfig { get; }
    public GoogleDriveConnector Drive { get; }
    public OneDriveConnector OneDrive { get; }
    public WebDavConnector WebDav { get; }
    public S3Connector S3 { get; }
    public SaveBackupService SaveBackups { get; }
    public RcloneMountService Mounts { get; }
    public ProfileStore Profiles { get; }
    public GameLibrary Library { get; }
    public CacheIndex CacheIndex { get; }
    public ApiKeyStore ApiKeys { get; }
    public WorkspaceMetaStore Workspace { get; }
    public StreamingEngine Engine { get; }
    public GameLauncher Launcher { get; }
    public GamePreparer Preparer { get; }
    public FullLocalInstaller Installer { get; }
    public MetricsCollector Metrics { get; }
    public PinKeeper Pins { get; }
    public ArchiveWarmer Archives { get; }
    /// <summary>Which folders File Explorer shows right now (so their files are fetched ahead); started by the desktop app only.</summary>
    public ExplorerFolderWatcher ExplorerFolders { get; }
    /// <summary>The speed check: measures at start, every few hours and on request that the drive is still fast, and says so when it is not.</summary>
    public SpeedGuard Speed { get; }
    public DependencyRepairService Repair { get; }
    public GitHubUpdateService Updater { get; }
    public Gemini.GeminiChatStore GeminiStore { get; }
    public Gemini.GeminiChatService GeminiChat { get; }
    public Gemini.GeminiSchedulerService GeminiScheduler { get; }

    public void NotifyStateChanged() => StateChanged?.Invoke();

    public void ApplyRepairedRclone(RcloneInfo info)
    {
        Rclone = info;
        Mounts.SetRclone(info);
        RefreshDependencies();
        StateChanged?.Invoke();
    }

    public async Task PrepareForUpdateAsync(CancellationToken ct = default)
    {
        _updatingInProgress = true;
        _respawnEngineOnDispose = false;
        try
        {
            _log.LogInformation("Preparing Cloud-SSD for in-place update: unmounting drives safely...");
            if (BackgroundEngineHost.IsEngineRunning()) BackgroundEngineHost.RequestEngineYield();
            Metrics.Dispose();
            Mirror.Dispose();
            Hybrid.Dispose();
            await MobileBridge.DisposeAsync();
            await Mounts.UnmountAllAsync(TimeSpan.FromSeconds(30));
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Non-fatal error while preparing for update");
        }
    }

    /// <summary>
    /// A folder that is open in File Explorer: when it is on a cloud drive (directly, or through a link of the fast
    /// drive), its files are fetched ahead. Folders on this PC's own disks need nothing.
    /// </summary>
    private void OnExplorerFolder(string path)
    {
        if (CloudPlaceOf(path) is { } place) Archives.OnDirectoryListed(place.MountId, place.Dir);
    }

    /// <summary>Which cloud drive and which folder in it a Windows path is; null when it is not on a cloud drive.</summary>
    public (string MountId, string Dir)? CloudPlaceOf(string path)
    {
        foreach (var hop in new[] { path, ThroughFastDrive(path) })
        {
            if (hop is null) continue;
            foreach (var s in Mounts.Sessions)
                if (s.State == MountState.Mounted && hop.StartsWith(s.Root, StringComparison.OrdinalIgnoreCase))
                    return (s.Id, hop[s.Root.Length..].Replace('\\', '/').Trim('/'));
        }
        return null;
    }

    /// <summary>
    /// A path inside the fast drive ("Z:\Photos\Trip", or the folder behind the letter) whose first folder is a link
    /// to the cloud drive, rewritten to where the link points ("X:\Photos\Trip"). Null for anything else.
    /// </summary>
    private string? ThroughFastDrive(string path)
    {
        var st = Hybrid.Status;
        if (!st.Enabled) return null;
        var roots = new[] { st.Letter + "\\", st.Root.TrimEnd('\\') + "\\" };
        var root = roots.FirstOrDefault(r => r.Length > 1 && path.StartsWith(r, StringComparison.OrdinalIgnoreCase));
        if (root is null) return null;
        var parts = path[root.Length..].Split('\\', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        try
        {
            var first = new DirectoryInfo(Path.Combine(st.Root, parts[0]));
            if (first.LinkTarget is not { } target) return null;
            return parts.Length == 1 ? target : Path.Combine(target, parts[1]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
    public LocalMobileBridgeService MobileBridge { get; }

    private Remote.RemotePcManager? _remotePcs;
    /// <summary>
    /// The other PCs this one is paired with as a laptop ("Other PCs" page). Made when first used: the command line
    /// never starts it.
    /// </summary>
    public Remote.RemotePcManager RemotePcs => LazyInitializer.EnsureInitialized(ref _remotePcs, () =>
        new Remote.RemotePcManager(Paths.RemoteDirectory, () => Settings.MobileBridge.PcId,
            () => MobileBridge.IsRunning ? MobileBridge.Port : null, LoggerFactory.CreateLogger("RemotePcs"),
            // Pairing back: the other PC gets a key to this one (with nothing allowed yet), while this PC's bridge runs.
            issueBack: (pcId, name) => MobileBridge.IsRunning ? MobileBridge.IssueTokenForPc(pcId, name, "desktop") : null,
            revokeBack: deviceId => MobileBridge.RemoveDevice(deviceId)));

    public SmartStorageOffloaderService Offloader { get; }
    /// <summary>Sends a program's folder to the cloud drive and brings it back (Apps page).</summary>
    public AppMover AppMover { get; }
    /// <summary>"Files when it is off": the copy of this PC's own files in the cloud (runs only while a device and this PC both said yes).</summary>
    public Mirror.DeviceMirrorService Mirror { get; }
    /// <summary>The "fast drive": the drive letter is a folder on this PC, uploaded behind (off unless switched on in Cloud Drives).</summary>
    public Hybrid.HybridDriveService Hybrid { get; }
    /// <summary>Space &amp; RAM: where the disks' space and the RAM go, live; started by the desktop app (not by the command line).</summary>
    public SpaceService Space { get; }
    /// <summary>Gemini AI assistant: file summarization, Q&amp;A, and semantic tagging.</summary>
    public Gemini.GeminiService Gemini { get; }
    /// <summary>RAM auto mode and game mode. Kept here, not in a page, so the Dashboard can show what they last did.</summary>
    public MemoryRelief MemoryRelief { get; } = new();
    public GameMode GameMode { get; } = new();
    public IReadOnlyList<DependencyStatus> Dependencies { get; private set; } = [];
    public IReadOnlyList<RemoteEntry> Remotes { get; private set; } = [];
    /// <summary>Google Drive accounts still signed in through rclone's shared OAuth client, which rclone retires during 2026.</summary>
    public IReadOnlyList<string> SharedClientRemotes { get; private set; } = [];
    /// <summary>Combined drives (rclone unions): union remote name → the account remotes it joins.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Unions { get; private set; } = new Dictionary<string, IReadOnlyList<string>>();
    /// <summary>Live identity (Gmail address, name) and storage of each connected account; filled by <see cref="RefreshAccountsAsync"/>.</summary>
    public IReadOnlyDictionary<string, CloudAccountInfo> Accounts { get; private set; } = new Dictionary<string, CloudAccountInfo>();
    public DateTime AccountsRefreshedAt { get; private set; }
    private readonly SemaphoreSlim _accountsGate = new(1, 1);
    public LaunchSession? CurrentLaunch { get; private set; }

    /// <summary>The cloud account a game's save backups go to: the one behind its drive, else the first account.</summary>
    public string? SaveRemoteFor(GameEntry game) => Mounts.Get(game.MountId)?.Definition.RemoteName ?? Remotes.FirstOrDefault()?.Name;
    public bool DiskPressure => _diskPressure;
    public string CpxPath => Path.Combine(AppPaths.AppDirectory, "cpx.exe");

    /// <summary>Cumulative prefetch accounting over finished sessions (plus live sessions in <see cref="StreamingEngine.PrefetchTotals"/>).</summary>
    public long FinishedUsefulBytes, FinishedWastedBytes;
    public SessionSummary? LastSession { get; private set; }

    public event Action? StateChanged;

    public static AppHost Create(AppPaths? paths = null) => new(paths ?? new AppPaths());

    /// <summary>
    /// Prevents two Cloud-SSD instances from owning the same data/cache directories (concurrent cache ownership
    /// would corrupt rclone's cache). When the silent background storage engine holds the lock, requests a clean
    /// zero-downtime handover first so the desktop UI can open immediately.
    /// </summary>
    public bool TryAcquireInstanceLock(bool allowEngineYield = true)
    {
        var lockFile = Path.Combine(Paths.DataRoot, "instance.lock");
        if (TryOpenLock(lockFile)) return true;

        if (allowEngineYield && BackgroundEngineHost.IsEngineRunning() && BackgroundEngineHost.RequestEngineYield())
        {
            var deadline = DateTime.UtcNow.AddSeconds(8);
            while (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(50);
                if (TryOpenLock(lockFile)) return true;
            }
        }
        return false;
    }

    private bool TryOpenLock(string lockFile)
    {
        try
        {
            _instanceLock = new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException) { return false; }
    }

    public async Task InitializeAsync(bool restoreMounts = true, CancellationToken ct = default)
    {
        _log.LogInformation("Cloud-SSD starting (data root {Root})", Paths.DataRoot);
        if (restoreMounts && BackgroundEngineHost.IsDesktopProcess())
            StartWithWindows.MigrateLegacyRunEntry(Settings.BackgroundStorageEnabled);
        if (Settings.MobileBridge.Enabled) MobileBridge.Start();
        Rclone = await RcloneLocator.LocateAsync(Settings.RclonePathOverride, Paths.DataRoot, ct);
        if (Rclone == null && restoreMounts)
        {
            _log.LogWarning("rclone missing on startup; attempting automatic internal restore...");
            var (_, repaired, msg) = await Repair.RepairRcloneAsync(Settings.RclonePathOverride, null, ct);
            if (repaired != null)
            {
                Rclone = repaired;
                _log.LogInformation("{Msg}", msg);
            }
        }
        if (Rclone != null)
        {
            Mounts.SetRclone(Rclone);
            _log.LogInformation("Using {Version} at {Path}", Rclone.Version, Rclone.Path);
        }
        else _log.LogError("rclone not found");
        RefreshDependencies();
        await RefreshRemotesAsync(ct);
        _diskTimer = new Timer(_ => CheckDisk(), null, TimeSpan.Zero, TimeSpan.FromSeconds(10));

        if (Rclone != null)
        {
            foreach (var s in await Mounts.AdoptExistingAsync(ct))
                CacheIndex.Register(s.Id, s.CacheDir, s.Definition.RemotePath);
            // The fast drive takes its letter first, so a cloud drive looking for a free letter does not sit on it.
            if (restoreMounts) Hybrid.ClaimLetter();
            if (restoreMounts) await RestoreMountsAsync(ct);
        }
        if (restoreMounts) Hybrid.Start();
        if (restoreMounts) ExplorerFolders.Start();
        if (restoreMounts) Speed.Start();
        if (restoreMounts) GeminiScheduler.Start();
        if (Settings.MobileBridge.Enabled) MobileBridge.Start();
        Metrics.Start();
        StateChanged?.Invoke();
        _ = RefreshAccountsAsync(CancellationToken.None);
    }

    /// <summary>
    /// Connects the drives that connect by themselves (when that is switched on) and are not connected yet: at start,
    /// and again once something they needed has arrived (WinFsp was installed).
    /// </summary>
    public async Task RestoreMountsAsync(CancellationToken ct = default)
    {
        if (Rclone == null || !Settings.RestoreMountsOnStartup) return;
        foreach (var def in Settings.Mounts.Where(m => m.AutoMount))
        {
            if (Mounts.Get(def.Id) != null) continue;
            try { await MountAsync(def, ct); }
            catch (Exception e) { _log.LogError("Could not restore mount {Name}: {Error}", def.DisplayName, e.Message); }
        }
        StateChanged?.Invoke();
    }

    public void RefreshDependencies()
    {
        Dependencies = DependencyChecker.CheckAll(Rclone?.Path, Rclone?.Version, Paths.CacheRootFor(Settings), Settings.Cache.MinFreeSpaceBytes);
    }

    public async Task RefreshRemotesAsync(CancellationToken ct = default)
    {
        if (Rclone is null) return;
        try
        {
            // "Connected once, connected for good": an accounts file that went missing, empty or unreadable (several
            // rclone processes write it without a lock) is put back from the last good copy before anything reads it.
            RcloneConfig.RestoreIfLost();
            IReadOnlyList<RemoteEntry> listed;
            try { listed = await RcloneConfig.ListRemotesAsync(Rclone, ct); }
            catch (InvalidOperationException) when (RcloneConfig.RestoreUnreadable()) { listed = await RcloneConfig.ListRemotesAsync(Rclone, ct); }
            await RcloneConfig.RememberGoodAsync(Rclone, listed, ct);
            var dump = await RcloneConfig.DumpAsync(Rclone, ct);
            // rclone refuses a union of one account, so with a single account the "All Accounts" remote is an alias of
            // that account (see CombinedRemoteSpec). Everywhere else it is treated as what it stands for: a combined
            // drive of one account, not an extra account.
            var solo = RcloneConfigService.Aliases(dump).FirstOrDefault(a => a.Name == CombinedRemote);
            Remotes = listed.Select(r => r.Name == CombinedRemote && r.Type == "alias" ? r with { Type = "union" } : r).ToList();
            foreach (var r in Remotes) _remoteTypes[r.Name] = r.Type;
            SharedClientRemotes = RcloneConfigService.SharedClientDriveRemotes(dump);
            Unions = RcloneConfigService.Unions(dump).Concat(RcloneConfigService.Combines(dump))
                .Concat(solo.Name != null ? new[] { (Name: solo.Name, Upstreams: solo.Target) } : [])
                .ToDictionary(u => u.Name, u => RcloneConfigService.UpstreamRemotes(u.Upstreams));
            // Forget accounts that were disconnected; newly connected ones appear after RefreshAccountsAsync.
            Accounts = Accounts.Where(a => Remotes.Any(r => r.Name == a.Key)).ToDictionary(a => a.Key, a => a.Value);
            // Drives right after the PC starts: an account whose root folder id is not saved yet (a newly connected
            // one) gets it saved once, in the background; see RcloneConfigService.SaveRootFolderIdsAsync.
            if (RcloneConfigService.DriveRemotesWithoutRootId(dump).Count > 0) SaveRootFolderIdsInBackground();
        }
        catch (Exception e) { _log.LogWarning("Listing rclone remotes failed: {Error}", e.Message); }
    }

    private int _rootIdsBusy;
    private DateTime _rootIdsTriedAt = DateTime.MinValue;

    /// <summary>
    /// Never waited for, one run at a time, and at most every ten minutes: under the shared Google key each lookup
    /// can be held back by Google, and asking again and again would only use up the same quota the drives need.
    /// </summary>
    private void SaveRootFolderIdsInBackground()
    {
        if (Rclone is not { } rclone) return;
        if (DateTime.UtcNow - _rootIdsTriedAt < TimeSpan.FromMinutes(10)) return;
        if (Interlocked.Exchange(ref _rootIdsBusy, 1) == 1) return;
        _rootIdsTriedAt = DateTime.UtcNow;
        _ = Task.Run(async () =>
        {
            try { await RcloneConfig.SaveRootFolderIdsAsync(rclone); }
            catch (Exception e) { _log.LogDebug("Saving root folder ids failed: {Error}", e.Message); }
            finally { Interlocked.Exchange(ref _rootIdsBusy, 0); }
        });
    }

    /// <summary>
    /// Asks every connected account who it is (Gmail address) and how much storage it has. Takes a few seconds, so
    /// callers that only want fresh numbers start it without awaiting; <see cref="StateChanged"/> fires when it is done.
    /// </summary>
    public async Task RefreshAccountsAsync(CancellationToken ct = default, TimeSpan? maxAge = null)
    {
        if (Rclone is null) return;
        await _accountsGate.WaitAsync(ct);
        try
        {
            var remotes = Remotes;
            // A refresh that just finished (e.g. the one started at startup) is good enough for a caller that allows it.
            if (maxAge is { } age && DateTime.UtcNow - AccountsRefreshedAt < age && remotes.All(r => Accounts.ContainsKey(r.Name))) return;
            var rawInfos = await Drive.AccountInfoAsync(Rclone, remotes, ct, RemoteFsTarget);
            var infos = rawInfos.Select(i => EnrichAccountInfo(i)).ToList();
            Accounts = infos.ToDictionary(i => i.Remote);
            AccountsRefreshedAt = DateTime.UtcNow;
            // Remember the addresses, so drives and folders keep their names when the PC starts offline.
            var known = infos.Where(i => i.Email != null).ToDictionary(i => i.Remote, i => i.Email!);
            if (known.Any(k => Settings.AccountEmails.GetValueOrDefault(k.Key) != k.Value))
            {
                foreach (var (remote, email) in known) Settings.AccountEmails[remote] = email;
                SaveSettings();
            }
        }
        catch (Exception e) when (e is not OperationCanceledException) { _log.LogWarning("Reading account details failed: {Error}", e.Message); }
        finally { _accountsGate.Release(); }
        StateChanged?.Invoke();
    }

    /// <summary>The account remotes behind a remote: itself, or for a combined drive every account it joins.</summary>
    public IReadOnlyList<string> AccountsBehind(string remote) => Unions.TryGetValue(remote, out var ups) ? ups : [remote];

    /// <summary>The sign-in address of an account (live, else last known), or its internal name when never seen.</summary>
    public string AccountName(string remote) =>
        Accounts.GetValueOrDefault(remote)?.Email ?? Settings.AccountEmails.GetValueOrDefault(remote) ?? remote;

    /// <summary>What to call a remote on screen: its Gmail address when known, for a combined drive all of them.</summary>
    public string AccountLabel(string remote) => string.Join(" + ", AccountsBehind(remote).Select(AccountName));

    /// <summary>True for the union/combine remotes Cloud-SSD generates behind its two standard drives (not real accounts).</summary>
    public static bool IsGeneratedType(string type) => type is "union" or "combine";

    public const string CombinedRemote = "CloudSSD", SingleRemote = "Accounts";
    public const string CombinedMountId = "cloudssd", SingleMountId = "accounts";

    /// <summary>
    /// Keeps exactly two cloud drives, whatever accounts are connected:
    /// "Each Account" — one folder per account, so every account can be seen on its own; and
    /// "All Accounts" — every account joined into one drive whose size is the sum of the connected accounts.
    /// Any other cloud drive (one letter per account, the same account mounted twice) is disconnected and removed,
    /// and the same Gmail signed in twice is kept once. Only local logins and drive entries change — never cloud files.
    /// </summary>
    public async Task SyncStandardDrivesAsync(CancellationToken ct = default, bool removeUnfinishedLogins = false)
    {
        if (Rclone is not { } rclone) return;
        if (CurrentLaunch is { State: LaunchState.Running } l)
            throw new InvalidOperationException($"{l.Game.Name} is running from a cloud drive. Close it, then try again.");

        await _syncDrivesGate.WaitAsync(ct);
        try
        {
            await SyncStandardDrivesCoreAsync(rclone, removeUnfinishedLogins, ct);
        }
        finally
        {
            _syncDrivesGate.Release();
        }
    }

    private async Task SyncStandardDrivesCoreAsync(RcloneInfo rclone, bool removeUnfinishedLogins, CancellationToken ct)
    {
        await RefreshRemotesAsync(ct);
        // Entries without a type are leftovers of removed accounts; they must not show up as accounts.
        foreach (var broken in Remotes.Where(r => string.IsNullOrWhiteSpace(r.Type)).ToList())
            await RcloneConfig.DeleteRemoteAsync(rclone, broken.Name, ct);
        // At startup also Google entries that never finished signing in (the app was closed in the middle of a
        // sign-in): joined into the drives they would break them. Not while running, when a sign-in may be under way.
        if (removeUnfinishedLogins)
            foreach (var half in RcloneConfigService.DriveRemotesWithoutLogin(await RcloneConfig.DumpAsync(rclone, ct)))
            {
                _log.LogInformation("Removing unfinished sign-in {Remote}", half);
                await RcloneConfig.DeleteRemoteAsync(rclone, half, ct);
            }
        await RefreshRemotesAsync(ct);
        await RefreshAccountsAsync(ct, TimeSpan.FromSeconds(30));
        var dump = await RcloneConfig.DumpAsync(rclone, ct);
        var readOnly = RcloneConfigService.ReadOnlyDriveRemotes(dump);

        // Every real login once; of two sign-ins of the same Gmail the writable one stays.
        var logins = Remotes.Where(r => !IsGeneratedType(r.Type)).ToList();
        var accounts = logins.GroupBy(r => AccountName(r.Name), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(r => readOnly.Contains(r.Name)).First()).ToList();
        foreach (var twin in logins.Except(accounts))
        {
            _log.LogInformation("Removing second sign-in {Remote} of an account that is already connected", twin.Name);
            await RcloneConfig.DeleteRemoteAsync(rclone, twin.Name, ct);
        }

        // Drives other than the two standard ones go away. (":http…" style on-the-fly remotes are not accounts.)
        foreach (var m in Settings.Mounts.Where(m => m.Id is not (CombinedMountId or SingleMountId) && !m.RemoteName.StartsWith(':')).ToList())
        {
            if (Mounts.Get(m.Id) != null) await UnmountAsync(m.Id);
            Settings.Mounts.Remove(m);
        }
        foreach (var old in Remotes.Where(r => IsGeneratedType(r.Type) && r.Name is not (CombinedRemote or SingleRemote)).ToList())
            await RcloneConfig.DeleteRemoteAsync(rclone, old.Name, ct);

        if (accounts.Count == 0)
        {
            foreach (var m in Settings.Mounts.Where(m => m.Id is CombinedMountId or SingleMountId).ToList())
            {
                if (Mounts.Get(m.Id) != null) await UnmountAsync(m.Id);
                Settings.Mounts.Remove(m);
            }
            foreach (var name in new[] { CombinedRemote, SingleRemote }.Where(n => Remotes.Any(r => r.Name == n)))
                await RcloneConfig.DeleteRemoteAsync(rclone, name, ct);
            SaveSettings();
            await RefreshRemotesAsync(ct);
            StateChanged?.Invoke();
            return;
        }

        var orderedNames = UploadRoutingSettings.OrderRemotes(accounts.Select(r => r.Name).ToList(), Settings.UploadRouting);
        var createPolicy = UploadRoutingModes.Normalize(Settings.UploadRouting.Mode);
        var combined = CombinedRemoteSpec(orderedNames, readOnly, RemoteFsTarget);
        var combineUpstreams = string.Join(' ', orderedNames.Select(r => $"{FolderName(AccountName(r))}={RemoteFsTarget(r)}"));
        var combinedNow = combined.Type == "alias"
            ? RcloneConfigService.Aliases(dump).FirstOrDefault(a => a.Name == CombinedRemote).Target
            : RcloneConfigService.Unions(dump).FirstOrDefault(u => u.Name == CombinedRemote).Upstreams;
        var createPolicyNow = RcloneConfigService.UnionCreatePolicy(dump, CombinedRemote);
        var unionChanged = combinedNow != combined.Value
            || (combined.Type == "union" && !string.Equals(createPolicyNow, createPolicy, StringComparison.OrdinalIgnoreCase));
        var combineChanged = RcloneConfigService.Combines(dump).FirstOrDefault(u => u.Name == SingleRemote).Upstreams != combineUpstreams;
        if (unionChanged)
            await RcloneConfig.WriteRemoteAsync(rclone, CombinedRemote, combined.Type, combined.Type == "alias"
                ? [(combined.Key, combined.Value)]
                : [(combined.Key, combined.Value), ("action_policy", "epmfs"), ("create_policy", createPolicy), ("search_policy", "ff")], ct);
        if (combineChanged)
            await RcloneConfig.WriteRemoteAsync(rclone, SingleRemote, "combine", [("upstreams", combineUpstreams)], ct);
        await RefreshRemotesAsync(ct);

        var all = StandardDrive(CombinedMountId, "All Accounts", CombinedRemote, 'Z');
        all.ReadOnly = accounts.All(r => readOnly.Contains(r.Name));
        var each = StandardDrive(SingleMountId, "Each Account", SingleRemote, 'Y');
        if (Settings.Mounts.All(m => m.Id != Settings.SmartOffload.TargetMountId)) Settings.SmartOffload.TargetMountId = CombinedMountId;
        SaveSettings();

        foreach (var (def, changed) in new[] { (each, combineChanged), (all, unionChanged) })
        {
            try
            {
                // A running mount keeps the account list it started with, so it reconnects when that list changed.
                if (changed && Mounts.Get(def.Id) != null) await UnmountAsync(def.Id);
                if (Mounts.Get(def.Id) == null)
                {
                    var s = await MountAsync(def, ct);
                    def.DriveLetter = s.DriveLetter.ToString();
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _log.LogError("Could not connect drive {Name}: {Error}", def.DisplayName, e.Message);
            }
        }
        SaveSettings();
        StateChanged?.Invoke();
        _ = RefreshAccountsAsync(CancellationToken.None); // sizes of the two drives themselves
    }

    /// <summary>
    /// How the remote behind "All Accounts" is defined. Several accounts are joined by a union; read-only sign-ins
    /// are shown in it but never chosen for new files (":ro"). rclone refuses a union of a single account ("union
    /// can't point to a single upstream"), so one account is exposed through an alias of that account instead.
    /// </summary>
    /// <summary>The rclone fs path for a remote: its root ("remote:") or configured S3 bucket ("remote:bucket").</summary>
    public string RemoteFsTarget(string remote) =>
        Settings.S3Accounts.TryGetValue(remote, out var s3) && !string.IsNullOrWhiteSpace(s3.Bucket)
            ? $"{remote}:{s3.Bucket.Trim('/')}"
            : remote + ":";

    public static (string Type, string Key, string Value) CombinedRemoteSpec(IReadOnlyList<string> accounts, IReadOnlyCollection<string> readOnly) =>
        CombinedRemoteSpec(accounts, readOnly, null);

    public static (string Type, string Key, string Value) CombinedRemoteSpec(IReadOnlyList<string> accounts, IReadOnlyCollection<string> readOnly, Func<string, string>? targetFor) =>
        accounts.Count == 1
            ? ("alias", "remote", targetFor?.Invoke(accounts[0]) ?? accounts[0] + ":")
            : ("union", "upstreams", string.Join(' ', accounts.Select(a => (targetFor?.Invoke(a) ?? a + ":") + (readOnly.Contains(a) ? ":ro" : ""))));

    /// <summary>Enriches live rclone account info with user-configured S3 bucket metadata and optional quota cap.</summary>
    private CloudAccountInfo EnrichAccountInfo(CloudAccountInfo info)
    {
        if (!Settings.S3Accounts.TryGetValue(info.Remote, out var meta)) return info;
        var displayName = string.IsNullOrWhiteSpace(info.DisplayName) ? $"{meta.Provider} · {meta.Bucket}" : info.DisplayName;
        if (info.TotalBytes is null && meta.QuotaBytes is { } quota && quota > 0)
        {
            long? free = info.UsedBytes is { } used ? Math.Max(0, quota - used) : null;
            return info with { Email = info.Email ?? displayName, DisplayName = displayName, TotalBytes = quota, FreeBytes = free };
        }
        return info with { Email = info.Email ?? displayName, DisplayName = displayName };
    }

    /// <summary>Updates the upload routing policy (and optional account priority list) and syncs the combined union drive.</summary>
    public Task SetUploadRoutingAsync(string? mode, IEnumerable<string>? priorityRemotes = null, CancellationToken ct = default) =>
        SetUploadRoutingAsync(mode, priorityRemotes, waitForMount: true, ct);

    public async Task SetUploadRoutingAsync(string? mode, IEnumerable<string>? priorityRemotes, bool waitForMount, CancellationToken ct = default)
    {
        if (mode != null) Settings.UploadRouting.Mode = UploadRoutingModes.Normalize(mode);
        if (priorityRemotes != null)
        {
            Settings.UploadRouting.PriorityRemotes = priorityRemotes
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Select(r => r.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        SaveSettings();
        StateChanged?.Invoke();
        if (Rclone is null) return;

        if (waitForMount)
        {
            await SyncStandardDrivesAsync(ct);
        }
        else
        {
            var bgCt = _shutdownCts.Token;
            _ = Task.Run(async () =>
            {
                try { await SyncStandardDrivesAsync(bgCt); }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { }
                catch (Exception ex) { _log.LogWarning("Background upload routing sync failed: {Error}", ex.Message); }
            }, CancellationToken.None);
        }
    }

    private MountDefinition StandardDrive(string id, string displayName, string remote, char preferredLetter)
    {
        var def = Settings.Mounts.FirstOrDefault(m => m.Id == id);
        if (def is null)
        {
            var free = !DriveInfo.GetDrives().Any(d => char.ToUpperInvariant(d.Name[0]) == preferredLetter);
            def = new MountDefinition { Id = id, AutoMount = true, DriveLetter = free ? preferredLetter.ToString() : null };
            Settings.Mounts.Add(def);
        }
        def.DisplayName = displayName;
        def.RemoteName = remote;
        def.RemotePath = "";
        return def;
    }

    /// <summary>An account name usable as a folder name inside the "Each Account" drive (no spaces or path characters).</summary>
    private static string FolderName(string account) =>
        new(account.Select(c => char.IsWhiteSpace(c) || c is '=' or ':' or '/' or '\\' or '"' or '*' or '?' or '<' or '>' or '|' ? '_' : c).ToArray());

    public void SaveSettings() => SettingsStore.Save(Settings);

    public string? RemoteTypeOf(string remoteName) =>
        remoteName.StartsWith(':') ? remoteName.TrimStart(':') : _remoteTypes.GetValueOrDefault(remoteName);

    /// <summary>Budget rclone may use for one mount, after protecting the free-space reserve.</summary>
    public CacheBudgetDecision BudgetFor(string mountId)
    {
        var root = Paths.CacheRootFor(Settings);
        Directory.CreateDirectory(root);
        var current = CacheInspector.Measure(Paths.MountCacheDir(Settings, mountId));
        var mounts = Math.Max(1, Settings.Mounts.Count(m => m.AutoMount || Mounts.Get(m.Id) != null));
        return DiskSafetyGuard.Decide(Settings.Cache.BudgetBytes, Settings.Cache.MinFreeSpaceBytes, current.VolumeFreeBytes, current.PhysicalBytes, mounts);
    }

    public async Task<MountSession> MountAsync(MountDefinition def, CancellationToken ct = default)
    {
        if (Rclone is null) throw new InvalidOperationException("rclone was not found. See Diagnostics.");
        var budget = BudgetFor(def.Id);
        foreach (var w in budget.Warnings) _log.LogWarning("{Warning}", w);
        var cacheDir = Paths.MountCacheDir(Settings, def.Id);
        var req = new MountRequest(def, Settings.Cache, Settings.Network, cacheDir, Math.Max(16 * ByteSize.MiB, budget.EffectiveMaxBytes),
            Settings.Streaming.ReadProfilingEnabled, RemoteTypeOf(def.RemoteName));
        var s = await Mounts.MountAsync(req, ct);
        CacheIndex.Register(def.Id, cacheDir, def.RemotePath);
        if (s.DriveLetter.ToString() != def.DriveLetter)
        {
            def.DriveLetter ??= s.DriveLetter.ToString();
        }
        StateChanged?.Invoke();
        return s;
    }

    public async Task UnmountAsync(string mountId)
    {
        await Mounts.UnmountAsync(mountId, TimeSpan.FromSeconds(60));
        CacheIndex.Unregister(mountId);
        StateChanged?.Invoke();
    }

    private long? FileSize(string mountId, string mountPath)
    {
        var s = Mounts.Get(mountId);
        if (s is null) return null;
        try
        {
            var fi = new FileInfo(Path.Combine(s.Root, mountPath.Replace('/', '\\')));
            return fi.Exists ? fi.Length : null;
        }
        catch (IOException) { return null; }
    }

    private IReadOnlyList<(MountSession, string)> PinnedTargets()
    {
        var list = new List<(MountSession, string)>();
        foreach (var p in Settings.Cache.PinnedPaths)
        {
            // Stored as "<mountId>:<path in mount>".
            var i = p.IndexOf(':');
            if (i <= 0) continue;
            if (Mounts.Get(p[..i]) is { } m) list.Add((m, p[(i + 1)..]));
        }
        return list;
    }

    private void CheckDisk()
    {
        try
        {
            var root = Paths.CacheRootFor(Settings);
            Directory.CreateDirectory(root);
            var (free, _) = DiskInfo.FreeSpace(root);
            var pressure = DiskSafetyGuard.Pressure(free, Settings.Cache.MinFreeSpaceBytes);
            var was = _diskPressure;
            _diskPressure = pressure != Cache.DiskPressure.Normal;
            if (_diskPressure && !was) _log.LogWarning("Disk space low ({Free} free, reserve {Reserve}); prefetching paused", ByteSize.Format(free), ByteSize.Format(Settings.Cache.MinFreeSpaceBytes));
            if (!_diskPressure && was) _log.LogInformation("Disk space recovered; prefetching resumed");

            _ = SlowUploadsWhilePlayingAsync();

            // Smart Storage Saver check
            if (Settings.SmartOffload.Enabled)
            {
                _ = Offloader.CheckAndOffloadIfNeededAsync();
            }

            _ = Mirror.TickAsync();
        }
        catch (Exception) { }
    }

    /// <summary>Per drive: whether its uploads are slowed right now. A drive not in here yet gets its limit set once.</summary>
    private readonly ConcurrentDictionary<string, bool> _uploadsSlowed = new();

    /// <summary>
    /// While a game or a phone stream is in front, every cloud drive uploads slowly (camera backup, files copied
    /// to the drive, files being moved to the cloud), and gets its normal speed back afterwards. Slowed, not
    /// stopped: a stopped upload would start again from zero. A drive this app has not set yet is set either way,
    /// so a limit left behind by an earlier run of the app is lifted.
    /// </summary>
    private async Task SlowUploadsWhilePlayingAsync()
    {
        double slow = Settings.Network.GameUploadLimitMbps;
        bool playing = slow > 0 && GameActivity.IsPlaying(this);
        foreach (var s in Mounts.Sessions)
        {
            if (s.State != MountState.Mounted || s.Rc is null) continue;
            if (_uploadsSlowed.TryGetValue(s.Id, out var was) && was == playing) continue;
            try
            {
                await Mounts.SetBandwidthLimitAsync(s.Id, Settings.Network.HardLimitMbps, uploadMbps: playing ? slow : null);
                _uploadsSlowed[s.Id] = playing;
                if (playing) _log.LogInformation("Game in front: uploads of {Drive} slowed to {Mbps} Mbps", s.Definition.DisplayName, slow);
                else if (was) _log.LogInformation("Game over: uploads of {Drive} back to normal speed", s.Definition.DisplayName);
            }
            catch (Exception e) when (e is HttpRequestException or RcException or TaskCanceledException) { }
        }
    }

    // ---------------- games ----------------

    public async Task<GameEntry> AddGameAsync(string mountId, string rootInMount, string? name = null, CancellationToken ct = default)
    {
        var mount = Mounts.Get(mountId) ?? throw new InvalidOperationException("The drive is not mounted.");
        var root = Path.Combine(mount.Root, rootInMount.Replace('/', '\\'));
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        var scan = await Task.Run(() => GameScanner.Scan(root, ct: ct), ct);
        var g = new GameEntry
        {
            Name = name ?? Path.GetFileName(root.TrimEnd('\\')),
            MountId = mountId,
            RootPath = rootInMount.Replace('\\', '/').Trim('/'),
            Executable = scan.Executables.FirstOrDefault()?.RelativePath,
        };
        var summary = Profiles.Summary(g.Id, Settings.Streaming.StartupWindow);
        g.Compatibility = CompatibilityAnalyzer.Analyze(scan, g.Executable, Settings.Network.EffectiveMbps, null, summary.Sessions);
        if (g.Executable != null && PeInspector.TryRead(Path.Combine(root, g.Executable)) is { } pe)
        {
            g.Compatibility.Architecture = pe.Machine.ToString();
            CompatibilityAnalyzer.AddDependencyIssues(g.Compatibility, DependencyResolver.Check(pe, Path.GetDirectoryName(Path.Combine(root, g.Executable))!, root));
        }
        g.Mode = g.Compatibility.RecommendedMode == ExecutionMode.FullLocal ? ExecutionMode.CloudDirect : g.Compatibility.RecommendedMode;
        if (g.Mode == ExecutionMode.HybridOptimized && !DependencyChecker.CanCreateSymlinks()) g.Mode = ExecutionMode.CloudDirect;
        Library.Save(g);
        _log.LogInformation("Added game {Name} ({Files} files, {Size}); compatibility: {Level}", g.Name, scan.FileCount, ByteSize.Format(scan.TotalBytes), g.Compatibility.Level);
        return g;
    }

    public async Task<PrepareReport> PrepareAsync(GameEntry g, IProgress<IReadOnlyList<PrepareStep>>? steps, IProgress<PrepareProgress>? progress, CancellationToken ct)
    {
        if (Rclone is null) throw new InvalidOperationException("rclone was not found.");
        var mount = Mounts.Get(g.MountId);
        if (mount is null && Settings.Mounts.FirstOrDefault(m => m.Id == g.MountId) is { } def && g.Mode != ExecutionMode.FullLocal)
            mount = await MountAsync(def, ct);
        var report = await Preparer.PrepareAsync(g, mount, Settings, Rclone, steps, progress, ct);
        Library.Save(g);
        SaveSettings();
        _log.LogInformation("Prepare {Game}: {Status} - {Headline}", g.Name, report.Status, report.Headline);
        return report;
    }

    public async Task<LaunchSession> PlayAsync(GameEntry g, CancellationToken ct = default)
    {
        if (CurrentLaunch is { State: LaunchState.Running }) throw new InvalidOperationException($"{CurrentLaunch.Game.Name} is already running.");
        MountSession? mount = null;
        if (g.Mode != ExecutionMode.FullLocal)
        {
            mount = Mounts.Get(g.MountId);
            if (mount is not { State: MountState.Mounted })
            {
                var def = Settings.Mounts.FirstOrDefault(m => m.Id == g.MountId) ?? throw new InvalidOperationException("The game's cloud drive is not configured.");
                mount = await MountAsync(def, ct);
            }
        }
        GameSession? session = null;
        if (mount != null && Settings.Streaming.ReadProfilingEnabled)
        {
            session = Engine.BeginSession(g.Id, mount.Id, g.RootPath, g.Mode.ToString());
            if (g.GameAwareEnabled) StartGameAware(g, session);
        }
        LaunchSession launch;
        try
        {
            launch = Launcher.Launch(g, mount?.Root);
        }
        catch
        {
            if (session != null) Engine.EndSession(g.Id, save: false);
            StopGameAware(g.Id);
            throw;
        }
        CurrentLaunch = launch;
        g.LastPlayed = DateTime.Now;
        Library.Save(g);
        _log.LogInformation("Launched {Game} in {Mode} mode: {Exe}", g.Name, g.Mode, launch.Executable);
        StateChanged?.Invoke();
        _ = launch.Completion.ContinueWith(t => OnLaunchEnded(g, t.Result), TaskScheduler.Default);
        return launch;
    }

    /// <summary>
    /// Starts a program picked on the Apps page. Plain: like a double click in the Start menu. As a game: through
    /// <see cref="PlayAsync"/>, so game mode frees RAM, uploads slow down and the run is remembered in the library.
    /// </summary>
    public async Task<LaunchSession?> LaunchAppAsync(AppItem app, bool asGame, CancellationToken ct = default)
    {
        if (!asGame)
        {
            AppCatalog.Start(app);
            _log.LogInformation("Started {App} from the Apps page", app.Name);
            return null;
        }
        return await PlayAsync(GameFor(app), ct);
    }

    /// <summary>The library entry of a program from the Apps page: the one it already has, or a new one that points at its folder.</summary>
    public GameEntry GameFor(AppItem app)
    {
        static bool Same(string? a, string? b) => string.Equals(a?.Trim('/', '\\'), b?.Trim('/', '\\'), StringComparison.OrdinalIgnoreCase);
        string exe = Path.GetRelativePath(app.InstallDir, app.ExePath).Replace('\\', '/');
        var mount = Mounts.Sessions.FirstOrDefault(s => s.State == MountState.Mounted && app.ExePath.StartsWith(s.Root, StringComparison.OrdinalIgnoreCase));
        GameEntry? g;
        if (mount != null)
        {
            string root = Path.GetRelativePath(mount.Root, app.InstallDir).Replace('\\', '/');
            g = Library.All().FirstOrDefault(x => x.MountId == mount.Id && Same(x.RootPath, root))
                ?? new GameEntry { Name = app.Name, MountId = mount.Id, RootPath = root, Mode = ExecutionMode.CloudDirect, Arguments = app.Arguments, CloudSaveSyncEnabled = false };
        }
        else
        {
            g = Library.All().FirstOrDefault(x => x.MountId == "" && x.Mode == ExecutionMode.FullLocal && Same(x.LocalRoot, app.InstallDir) && Same(x.Executable, exe))
                ?? new GameEntry
                {
                    Name = app.Name, Mode = ExecutionMode.FullLocal, LocalRoot = app.InstallDir, Arguments = app.Arguments, CloudSaveSyncEnabled = false,
                    Readiness = ReadinessStatus.ReadyToLaunch, ReadinessDetail = "It is on this PC's own disk: nothing to prepare.",
                };
        }
        g.Executable ??= exe;
        if (g.WorkingDirectory == null && app.WorkDir.StartsWith(app.InstallDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)
            && !Same(app.WorkDir, Path.GetDirectoryName(app.ExePath)))
            g.WorkingDirectory = Path.GetRelativePath(app.InstallDir, app.WorkDir).Replace('\\', '/');
        Library.Save(g);
        return g;
    }

    private void OnLaunchEnded(GameEntry g, LaunchDiagnostics d)
    {
        StopGameAware(g.Id);
        var summary = Engine.EndSession(g.Id);
        if (summary != null)
        {
            LastSession = summary;
            Interlocked.Add(ref FinishedUsefulBytes, summary.UsefulPrefetchBytes);
            Interlocked.Add(ref FinishedWastedBytes, summary.WastedPrefetchBytes);
        }
        var fresh = Library.Get(g.Id) ?? g;
        var verified = !d.LikelyFailure && d.Runtime >= TimeSpan.FromSeconds(60);
        if (verified && !fresh.VerifiedModes.Contains(d.Mode)) fresh.VerifiedModes.Add(d.Mode);
        if (verified && fresh.Compatibility != null && fresh.Compatibility.Level < CompatibilityLevel.NeedsLocalInstall)
            fresh.Compatibility.Level = CompatibilityLevel.Verified;
        fresh.LastLaunchResult = d.LikelyFailure
            ? $"Failed {d.Started:g}: {string.Join(" ", d.Notes)}"
            : $"Ran {Bandwidth.FormatDuration(d.Runtime)} on {d.Started:g} ({d.Mode})" + (summary != null
                ? $"; reads hit {summary.Hits}/{summary.Hits + summary.Misses}, stalls {summary.StallMs / 1000:0.0} s"
                : "");
        Library.Save(fresh);
        if (fresh.CloudSaveSyncEnabled)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var res = await SaveBackups.BackupAsync(fresh, Rclone, RcloneConfig, SaveRemoteFor(fresh));
                    if (res.Success)
                    {
                        Library.Save(fresh);
                        _log.LogInformation("Automatic save backup completed for {Game}: {Msg}", fresh.Name, res.Message);
                    }
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Automatic save backup failed for {Game}", fresh.Name);
                }
            });
        }
        _log.Log(d.LikelyFailure ? LogLevel.Warning : LogLevel.Information, "{Game} exited: {Result}", g.Name, fresh.LastLaunchResult);
        StateChanged?.Invoke();
    }

    private void StartGameAware(GameEntry g, GameSession session)
    {
        var server = new NamedPipeTelemetryServer(g.Id);
        var controller = new GameAwareController(new RegionAssetMap(), server,
            (p, tag) => Engine.ScheduleExternal(session, p, tag), prefix => Engine.CancelTagged(session, prefix));
        _gameAware[g.Id] = (server, controller);
        _log.LogInformation("Game-Aware telemetry listening on \\\\.\\pipe\\{Pipe}", server.PipeName);
    }

    private void StopGameAware(string gameId)
    {
        if (!_gameAware.TryRemove(gameId, out var ga)) return;
        ga.Controller.Dispose();
        _ = ga.Server.DisposeAsync();
    }

    public async Task ShutdownAsync(bool keepMounts, bool respawnBackgroundEngine = true)
    {
        Metrics.Dispose();
        _respawnEngineOnDispose = !_updatingInProgress
            && respawnBackgroundEngine
            && keepMounts
            && Settings.BackgroundStorageEnabled
            && BackgroundEngineHost.IsDesktopProcess()
            && BackgroundEngineHost.FindEngineExe() != null;
        if (keepMounts)
        {
            Mounts.DetachAll();
            _log.LogInformation("Exiting; drives stay mounted and will be re-attached on next start");
        }
        else
        {
            await Mounts.UnmountAllAsync(TimeSpan.FromSeconds(60));
            _log.LogInformation("Exiting; all drives unmounted");
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { _shutdownCts.Cancel(); } catch { }
        if (_remotePcs != null) await _remotePcs.DisposeAsync();
        _diskTimer?.Dispose();
        GeminiScheduler.Dispose();
        Mirror.Dispose();
        Hybrid.Dispose();
        Space.Dispose();
        Speed.Dispose();
        ExplorerFolders.Dispose();
        Archives.Dispose();
        Pins.Dispose();
        Metrics.Dispose();
        foreach (var id in _gameAware.Keys.ToList()) StopGameAware(id);
        await Engine.DisposeAsync();
        await MobileBridge.DisposeAsync();
        await Mounts.DisposeAsync();
        CacheIndex.Dispose();
        LoggerFactory.Dispose();
        _instanceLock?.Dispose();
        _instanceLock = null;
        if (_respawnEngineOnDispose)
        {
            _respawnEngineOnDispose = false;
            BackgroundEngineHost.LaunchDetached();
        }
    }
}
