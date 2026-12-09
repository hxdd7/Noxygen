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
    private readonly TimeSpan _pollInterval = TimeSpan.FromSeconds(5);
    private readonly TimeSpan _minimumSessionDuration = TimeSpan.FromSeconds(10);
    private readonly Dictionary<string, DateTime> _activeSessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _inAppTrackedKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public event Action<Game, DateTime, DateTime>? ExternalSessionRecorded;

    public bool IsRunning => _loopTask != null && !_loopTask.IsCompleted;

    public void MarkGameTrackedInApp(Game? game)
    {
        if (game == null) return;
        string key = GetGameKey(game);
        if (string.IsNullOrWhiteSpace(key)) return;

        lock (_lock)
        {
            _inAppTrackedKeys.Add(key);
            _activeSessions.Remove(key);
        }
    }

    public void UnmarkGameTrackedInApp(Game? game)
    {
        if (game == null) return;
        string key = GetGameKey(game);
        if (string.IsNullOrWhiteSpace(key)) return;

        lock (_lock)
        {
            _inAppTrackedKeys.Remove(key);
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

        lock (_lock)
        {
            ctsToDispose = _cts;
            taskToWait = _loopTask;
            _cts = null;
            _loopTask = null;
            _activeSessions.Clear();
        }

        if (ctsToDispose != null)
        {
            try { ctsToDispose.Cancel(); } catch { }
            try { taskToWait?.Wait(TimeSpan.FromSeconds(2)); } catch { }
            ctsToDispose.Dispose();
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
        var candidates = games
            .Where(g => g != null && !string.IsNullOrWhiteSpace(g.ExecutablePath))
            .Select(g => new
            {
                Game = g,
                ProcessName = Path.GetFileNameWithoutExtension(g.ExecutablePath),
                FullExePath = NormalizePath(g.ExecutablePath),
                InstallDir = NormalizePath(g.InstallPath)
            })
            .Where(x => !string.IsNullOrWhiteSpace(x.ProcessName))
            .ToList();

        if (candidates.Count == 0) return;

        var runningKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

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
                        var matched = MatchProcess(proc, group.Select(x => (x.Game, x.FullExePath, x.InstallDir)).ToList());
                        if (matched == null) continue;

                        string key = GetGameKey(matched);

                        lock (_lock)
                        {
                            if (_inAppTrackedKeys.Contains(key))
                            {
                                _activeSessions.Remove(key);
                                continue;
                            }

                            runningKeys.Add(key);

                            if (!_activeSessions.ContainsKey(key))
                            {
                                _activeSessions[key] = DateTime.UtcNow;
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
                DateTime startUtc = _activeSessions[key];
                _activeSessions.Remove(key);

                if (!_inAppTrackedKeys.Contains(key) && nowUtc - startUtc >= _minimumSessionDuration)
                {
                    exitedSessions.Add((key, startUtc));
                }
            }
        }

        foreach (var (key, startUtc) in exitedSessions)
        {
            var game = games.FirstOrDefault(g => string.Equals(GetGameKey(g), key, StringComparison.OrdinalIgnoreCase));
            if (game != null)
            {
                ExternalSessionRecorded?.Invoke(game, startUtc, nowUtc);
            }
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

            return null;
        }
        catch
        {
            // Protected/elevated processes can deny MainModule access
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

    private static string GetGameKey(Game game)
    {
        return !string.IsNullOrWhiteSpace(game.ExecutablePath)
            ? NormalizePath(game.ExecutablePath)
            : game.Title;
    }

    public void Dispose()
    {
        Stop();
    }
}
