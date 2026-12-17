using Noxygen.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Noxygen.Services;

public sealed class ExternalGameWatcherService : IDisposable
{
    public static ExternalGameWatcherService Shared { get; } = new();

    private readonly TimeSpan _pollInterval = TimeSpan.FromSeconds(5);
    private readonly TimeSpan _minimumSessionDuration = TimeSpan.FromSeconds(10);
    private readonly Dictionary<string, (Game Game, DateTime StartUtc)> _activeSessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _inAppTrackedKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public event Action<Game, DateTime, DateTime>? ExternalSessionRecorded;
    public event Action<Game?>? ActivePlayingGameChanged;

    public bool IsRunning => _loopTask != null && !_loopTask.IsCompleted;

    public Game? CurrentPlayingGame
    {
        get
        {
            lock (_lock)
            {
                return _activeSessions.Values
                    .OrderByDescending(x => x.StartUtc)
                    .Select(x => x.Game)
                    .FirstOrDefault();
            }
        }
    }

    public void MarkGameTrackedInApp(Game? game, string? extraProcessName = null)
    {
        if (game == null) return;

        bool changed = false;
        lock (_lock)
        {
            foreach (string key in GetAllGameKeys(game, extraProcessName))
            {
                _inAppTrackedKeys.Add(key);
                if (_activeSessions.Remove(key))
                {
                    changed = true;
                }
            }
        }

        if (changed)
        {
            ActivePlayingGameChanged?.Invoke(CurrentPlayingGame);
        }
    }

    public void UnmarkGameTrackedInApp(Game? game, string? extraProcessName = null)
    {
        if (game == null) return;

        lock (_lock)
        {
            foreach (string key in GetAllGameKeys(game, extraProcessName))
            {
                _inAppTrackedKeys.Remove(key);
                _activeSessions.Remove(key);
            }
        }
    }

    public void Start(Func<IReadOnlyList<Game>> getRegisteredGames)
    {
        lock (_lock)
        {
            if (IsRunning) return;

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _loopTask = Task.Run(() => WatchLoopAsync(getRegisteredGames, token), token);
        }
    }

    public void Stop()
    {
        CancellationTokenSource? ctsToDispose;
        Task? taskToWait;
        bool hadActive;

        lock (_lock)
        {
            ctsToDispose = _cts;
            taskToWait = _loopTask;
            _cts = null;
            _loopTask = null;
            hadActive = _activeSessions.Count > 0;
            _activeSessions.Clear();
        }

        if (ctsToDispose != null)
        {
            try { ctsToDispose.Cancel(); } catch { }
            try { taskToWait?.Wait(TimeSpan.FromSeconds(2)); } catch { }
            ctsToDispose.Dispose();
        }

        if (hadActive)
        {
            ActivePlayingGameChanged?.Invoke(CurrentPlayingGame);
        }
    }

    private async Task WatchLoopAsync(Func<IReadOnlyList<Game>> getRegisteredGames, CancellationToken token)
    {
        using var timer = new PeriodicTimer(_pollInterval);

        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                if (token.IsCancellationRequested) break;

                try
                {
                    IReadOnlyList<Game> games = getRegisteredGames();
                    if (games.Count > 0)
                    {
                        Tick(games);
                    }
                }
                catch
                {
                    // Keep watcher resilient across transient process errors
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
    }

    private void Tick(IReadOnlyList<Game> games)
    {
        var candidates = new List<(Game Game, string ProcessName, string FullExePath, string InstallDir, string CanonicalKey)>();

        foreach (var g in games.Where(g => g != null && !string.IsNullOrWhiteSpace(g.ExecutablePath)))
        {
            string canonicalKey = GetPrimaryGameKey(g);
            string fullExe = NormalizePath(g.ExecutablePath);
            string installDir = NormalizePath(g.InstallPath);
            string primaryProc = Path.GetFileNameWithoutExtension(g.ExecutablePath);

            if (!string.IsNullOrWhiteSpace(primaryProc))
            {
                candidates.Add((g, primaryProc, fullExe, installDir, canonicalKey));
            }

            foreach (string aliasProc in GetAliasProcessNames(g))
            {
                if (!string.Equals(aliasProc, primaryProc, StringComparison.OrdinalIgnoreCase))
                {
                    candidates.Add((g, aliasProc, fullExe, installDir, canonicalKey));
                }
            }
        }

        if (candidates.Count == 0) return;

        var runningKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool activeChanged = false;

        foreach (var group in candidates.GroupBy(c => c.ProcessName, StringComparer.OrdinalIgnoreCase))
        {
            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName(group.Key);
            }
            catch
            {
                continue;
            }

            try
            {
                foreach (var proc in processes)
                {
                    using (proc)
                    {
                        var matched = MatchProcess(
                            proc,
                            group.Select(x => (x.Game, x.FullExePath, x.InstallDir)).ToList());
                        if (matched == null) continue;

                        string canonicalKey = GetPrimaryGameKey(matched);

                        lock (_lock)
                        {
                            if (IsTrackedInAppLocked(matched, group.Key))
                            {
                                if (_activeSessions.Remove(canonicalKey))
                                {
                                    activeChanged = true;
                                }
                                continue;
                            }

                            runningKeys.Add(canonicalKey);

                            if (!_activeSessions.ContainsKey(canonicalKey))
                            {
                                _activeSessions[canonicalKey] = (matched, DateTime.UtcNow);
                                activeChanged = true;
                            }
                        }
                    }
                }
            }
            finally
            {
                foreach (var p in processes)
                {
                    p.Dispose();
                }
            }
        }

        List<(string Key, DateTime StartUtc)> exitedSessions = new();
        DateTime nowUtc = DateTime.UtcNow;

        lock (_lock)
        {
            var exitedKeys = _activeSessions.Keys
                .Where(k => !runningKeys.Contains(k) || _inAppTrackedKeys.Contains(k))
                .ToList();

            foreach (string key in exitedKeys)
            {
                var session = _activeSessions[key];
                _activeSessions.Remove(key);
                activeChanged = true;

                if (!_inAppTrackedKeys.Contains(key) && nowUtc - session.StartUtc >= _minimumSessionDuration)
                {
                    exitedSessions.Add((key, session.StartUtc));
                }
            }
        }

        if (activeChanged)
        {
            ActivePlayingGameChanged?.Invoke(CurrentPlayingGame);
        }

        foreach (var (key, startUtc) in exitedSessions)
        {
            var game = games.FirstOrDefault(g => string.Equals(GetPrimaryGameKey(g), key, StringComparison.OrdinalIgnoreCase));
            if (game != null)
            {
                ExternalSessionRecorded?.Invoke(game, startUtc, nowUtc);
            }
        }
    }

    private bool IsTrackedInAppLocked(Game game, string currentProcessName)
    {
        if (!string.IsNullOrWhiteSpace(currentProcessName) &&
            _inAppTrackedKeys.Contains($"proc:{currentProcessName}"))
        {
            return true;
        }

        foreach (string key in GetAllGameKeys(game, currentProcessName))
        {
            if (_inAppTrackedKeys.Contains(key))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<string> GetAliasProcessNames(Game game)
    {
        string combined = $"{game.Title} {game.ExecutablePath} {game.InstallPath}";
        if (combined.Contains("GTA", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("GTAV", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Grand Theft Auto", StringComparison.OrdinalIgnoreCase))
        {
            yield return "GTA5";
            yield return "GTA5_Enhanced";
        }
    }

    private static Game? MatchProcess(Process proc, List<(Game Game, string FullExePath, string InstallDir)> entries)
    {
        if (entries.Count == 1 && string.IsNullOrWhiteSpace(entries[0].FullExePath))
        {
            return entries[0].Game;
        }

        try
        {
            string? runningPath = proc.MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(runningPath))
            {
                return entries.Count == 1 ? entries[0].Game : null;
            }

            string normRunning = NormalizePath(runningPath);

            var exact = entries.FirstOrDefault(e =>
                !string.IsNullOrWhiteSpace(e.FullExePath) &&
                string.Equals(e.FullExePath, normRunning, StringComparison.OrdinalIgnoreCase));
            if (exact.Game != null) return exact.Game;

            var inInstallFolder = entries.FirstOrDefault(e =>
                !string.IsNullOrWhiteSpace(e.InstallDir) &&
                normRunning.StartsWith(e.InstallDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            if (inInstallFolder.Game != null) return inInstallFolder.Game;

            return entries.Count == 1 ? entries[0].Game : null;
        }
        catch
        {
            return entries.Count == 1 ? entries[0].Game : null;
        }
    }

    private static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return path.Trim();
        }
    }

    private static string GetPrimaryGameKey(Game game)
    {
        return !string.IsNullOrWhiteSpace(game.ExecutablePath)
            ? NormalizePath(game.ExecutablePath)
            : game.Title;
    }

    private static IEnumerable<string> GetAllGameKeys(Game game, string? extraProcessName)
    {
        string primary = GetPrimaryGameKey(game);
        if (!string.IsNullOrWhiteSpace(primary))
        {
            yield return primary;
        }

        if (!string.IsNullOrWhiteSpace(game.Title))
        {
            yield return $"title:{game.Title.Trim()}";
        }

        if (!string.IsNullOrWhiteSpace(game.ExecutablePath))
        {
            string exeProc = Path.GetFileNameWithoutExtension(game.ExecutablePath);
            if (!string.IsNullOrWhiteSpace(exeProc))
            {
                yield return $"proc:{exeProc}";
            }
        }

        foreach (string alias in GetAliasProcessNames(game))
        {
            yield return $"proc:{alias}";
        }

        if (!string.IsNullOrWhiteSpace(extraProcessName))
        {
            yield return $"proc:{extraProcessName}";
        }
    }

    public void Dispose()
    {
        Stop();
    }
}