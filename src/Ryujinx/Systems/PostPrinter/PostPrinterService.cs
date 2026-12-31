using Ryujinx.Common.Logging;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Ryujinx.Ava.Systems.PostPrinter
{
    public readonly record struct PrinterProgress(
        bool Running,
        bool Paused,
        int CompletedStrokes,
        int TotalStrokes,
        string CurrentTaskLabel,
        TimeSpan Elapsed,
        string StatusMessage);

    public static class PostPrinterService
    {
        // Splatoon 3 UI buttons (reference 1920x1080 -> Switch 1280x720 touch space)
        private static readonly (float X, float Y) SplatoonClear = SplatoonCanvasGeometry.UiRefToTouch1280(238f, 157f);
        private static readonly (float X, float Y) SplatoonPenSmall = SplatoonCanvasGeometry.UiRefToTouch1280(1055f, 160f);
        private static readonly (float X, float Y) SplatoonEraserSmall = SplatoonCanvasGeometry.UiRefToTouch1280(940f, 160f);

        // SMM2 (exact Switch 1280x720 touch space from dibujar_smm2.py:
        // col p receives x = 2p+319..2p+320, row q receives y = 2q+157..2q+158;
        // SMM2's touch grid has a 1px non-linearity around row 95, handled by per-row offset calibration)
        private const float Smm2TouchX0 = 320.0f;
        private const float Smm2TouchY0 = 158.0f;
        private const float Smm2PenSmallX = 646.2f;
        private const float Smm2PenSmallY = 66.0f;
        private const float Smm2EraserSmallX = 974.4f;
        private const float Smm2EraserSmallY = 66.0f;

        private static readonly object _lock = new();
        private static CancellationTokenSource _cts;
        private static readonly ManualResetEventSlim _pauseGate = new(true);
        private static bool _running;
        private static bool _paused;

        public static event Action<PrinterProgress> ProgressChanged;

        public static bool IsRunning
        {
            get { lock (_lock) return _running; }
        }

        public static bool IsPaused
        {
            get { lock (_lock) return _paused; }
        }

        public static void TogglePause()
        {
            lock (_lock)
            {
                if (!_running)
                {
                    return;
                }

                _paused = !_paused;
                if (_paused)
                {
                    _pauseGate.Reset();
                    VirtualTouchPointer.Release();
                }
                else
                {
                    _pauseGate.Set();
                }
            }
        }

        public static void Stop()
        {
            CancellationTokenSource cts;
            lock (_lock)
            {
                cts = _cts;
                _paused = false;
                _pauseGate.Set();
            }

            try { cts?.Cancel(); } catch { }
            VirtualTouchPointer.EndSession();
        }

        public static Task StartAsync(
            PrinterProcessedResult plan,
            PrinterSpeedProfile speed,
            bool clearCanvasFirst,
            int maxRounds = 6)
        {
            if (plan == null || plan.TotalStrokes == 0)
            {
                return Task.CompletedTask;
            }

            CancellationTokenSource cts;
            lock (_lock)
            {
                if (_running)
                {
                    return Task.CompletedTask;
                }

                _running = true;
                _paused = false;
                _pauseGate.Set();
                _cts = cts = new CancellationTokenSource();
            }

            int clampedRounds = Math.Clamp(maxRounds, 1, 12);
            return Task.Run(() => RunPrintAsync(plan, speed, clearCanvasFirst, clampedRounds, cts.Token));
        }

        private static async Task<SKBitmap> TryCaptureFrameAsync(CancellationToken ct)
        {
            AppHost host = RyujinxApp.MainWindow?.ViewModel?.AppHost;
            if (host == null)
            {
                return null;
            }

            try
            {
                using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));
                return await host.CaptureFrameAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return null;
            }
            catch
            {
                return null;
            }
        }

        private static async Task RunPrintAsync(
            PrinterProcessedResult plan,
            PrinterSpeedProfile speed,
            bool clearCanvasFirst,
            int maxRounds,
            CancellationToken ct)
        {
            (int tapDown, int tapPost, int downMs, int moveMs, int postMs) = speed switch
            {
                PrinterSpeedProfile.Fast => (32, 32, 24, 32, 28),
                PrinterSpeedProfile.Slow => (90, 95, 65, 85, 95),
                _ => (55, 55, 40, 50, 55),
            };

            Stopwatch sw = Stopwatch.StartNew();
            int completedInRound = 0;
            int totalInRound = plan.TotalStrokes;

            void Report(string label, string msg, int done, int total)
            {
                ProgressChanged?.Invoke(new PrinterProgress(
                    Running: true,
                    Paused: IsPaused,
                    CompletedStrokes: done,
                    TotalStrokes: Math.Max(1, total),
                    CurrentTaskLabel: label,
                    Elapsed: sw.Elapsed,
                    StatusMessage: msg));
            }

            try
            {
                VirtualTouchPointer.BeginSession();
                Logger.Info?.Print(LogClass.Application,
                    $"[OpenJinx][PostPrinter] Starting {plan.Preset} print ({plan.TotalStrokes} strokes, {plan.InkPixelCount} px, speed={speed}, maxRounds={maxRounds}).");

                SplatoonCanvasGeometry? splatoonGeom = null;
                (float X, float Y)? lastTouch = null;
                int[] smm2RowOffset = new int[PrinterImageProcessor.Smm2Height];
                int[] smm2RowMissCount = new int[PrinterImageProcessor.Smm2Height];
                List<(int Row, int ColStart, int ColEnd, int ColorIdx)> prevSmm2Strokes = [];

                if (plan.Preset == PrinterGamePreset.Splatoon3)
                {
                    if (clearCanvasFirst)
                    {
                        Report("Clearing", "Clearing Splatoon canvas...", 0, plan.TotalStrokes);
                        await VirtualTouchPointer.TapAsync(SplatoonClear.X, SplatoonClear.Y, 100, 480, ct);
                    }

                    // Capture framebuffer to dynamically detect the exact white canvas bounds at ANY resolution!
                    Report("Calibrating", "Detecting Splatoon canvas bounds from framebuffer...", 0, plan.TotalStrokes);
                    using SKBitmap initialFrame = await TryCaptureFrameAsync(ct);
                    if (initialFrame != null)
                    {
                        splatoonGeom = CanvasReadback.DetectSplatoonCanvas(initialFrame);
                        Logger.Info?.Print(LogClass.Application,
                            $"[OpenJinx][PostPrinter] Detected Splatoon canvas in {splatoonGeom.Value.FrameWidth}x{splatoonGeom.Value.FrameHeight} frame: " +
                            $"x0={splatoonGeom.Value.CanvasX0:F1}, y0={splatoonGeom.Value.CanvasY0:F1}, cell={splatoonGeom.Value.CellW:F2}x{splatoonGeom.Value.CellH:F2}");
                    }
                }

                double speedScale = 1.0;

                for (int round = 1; round <= maxRounds; round++)
                {
                    ct.ThrowIfCancellationRequested();
                    WaitIfPaused($"Round {round}/{maxRounds}", sw, completedInRound, totalInRound, ct);

                    List<PrinterColorTask> roundTasks;

                    if (round == 1 && (clearCanvasFirst || plan.Preset == PrinterGamePreset.Smm2))
                    {
                        // On SMM2 round 1 without clear, still read canvas so we only draw what's missing!
                        if (plan.Preset == PrinterGamePreset.Smm2 && maxRounds > 1)
                        {
                            using SKBitmap frame = await TryCaptureFrameAsync(ct);
                            if (frame != null)
                            {
                                int[,] actual = CanvasReadback.ReadSmm2Canvas(frame);
                                roundTasks = BuildSmm2DiffTasks(plan.Smm2Indices, actual, out int diffPx);
                                if (diffPx == 0)
                                {
                                    Report("Done", $"Done! Canvas already matches 100% ({sw.Elapsed.TotalSeconds:F1}s).", 1, 1);
                                    break;
                                }
                            }
                            else
                            {
                                roundTasks = plan.Tasks;
                            }
                        }
                        else
                        {
                            roundTasks = plan.Tasks;
                        }
                    }
                    else
                    {
                        // Wait briefly for the game to commit the previous round's strokes, then read framebuffer!
                        await Task.Delay(220, ct);
                        Report($"Round {round}/{maxRounds}", $"Round {round}/{maxRounds}: Reading canvas for auto-correction...", 0, 1);

                        using SKBitmap frame = await TryCaptureFrameAsync(ct);
                        if (frame == null)
                        {
                            Logger.Warning?.Print(LogClass.Application, "[OpenJinx][PostPrinter] Framebuffer capture unavailable; stopping after round 1.");
                            break;
                        }

                        if (plan.Preset == PrinterGamePreset.Splatoon3)
                        {
                            splatoonGeom ??= CanvasReadback.DetectSplatoonCanvas(frame);
                            bool[,] actual = CanvasReadback.ReadSplatoonCanvas(frame, splatoonGeom.Value, lastTouch);
                            roundTasks = BuildSplatoonDiffTasks(plan.SplatoonMask, actual, out int missingPx, out int extraPx);

                            Logger.Info?.Print(LogClass.Application,
                                $"[OpenJinx][PostPrinter] Round {round}: missing={missingPx} px, extra={extraPx} px.");

                            if (missingPx == 0 && extraPx == 0)
                            {
                                ProgressChanged?.Invoke(new PrinterProgress(
                                    Running: false,
                                    Paused: false,
                                    CompletedStrokes: plan.TotalStrokes,
                                    TotalStrokes: plan.TotalStrokes,
                                    CurrentTaskLabel: "Done",
                                    Elapsed: sw.Elapsed,
                                    StatusMessage: $"Done! 100% match verified in {round - 1} round(s) ({sw.Elapsed.TotalSeconds:F1}s)."));
                                return;
                            }

                            // Slow down slightly on correction rounds for pinpoint single-pixel accuracy.
                            speedScale = Math.Min(2.0, 1.0 + (round - 1) * 0.25);
                            int strokesCount = roundTasks.Sum(t => t.Strokes.Count);
                            Report($"Round {round}/{maxRounds}",
                                $"Round {round}/{maxRounds}: Correcting {missingPx} missing, {extraPx} extra ({strokesCount} strokes)...",
                                0, strokesCount);
                        }
                        else
                        {
                            int[,] actual = CanvasReadback.ReadSmm2Canvas(frame);

                            // Self-calibrate SMM2 per-row touch Y offset if a row's strokes landed 1px off
                            // (SMM2's touch-to-canvas grid is slightly non-linear around row ~95).
                            if (prevSmm2Strokes.Count > 0)
                            {
                                int adjusted = AdjustSmm2RowOffsets(plan.Smm2Indices, actual, prevSmm2Strokes, smm2RowOffset, smm2RowMissCount);
                                if (adjusted > 0)
                                {
                                    Logger.Info?.Print(LogClass.Application,
                                        $"[OpenJinx][PostPrinter] Round {round} (SMM2): adjusted Y touch offset on {adjusted} row(s).");
                                }
                            }

                            roundTasks = BuildSmm2DiffTasks(plan.Smm2Indices, actual, out int diffPx);

                            Logger.Info?.Print(LogClass.Application,
                                $"[OpenJinx][PostPrinter] Round {round} (SMM2): {diffPx} pixels differ.");

                            if (diffPx == 0)
                            {
                                ProgressChanged?.Invoke(new PrinterProgress(
                                    Running: false,
                                    Paused: false,
                                    CompletedStrokes: plan.TotalStrokes,
                                    TotalStrokes: plan.TotalStrokes,
                                    CurrentTaskLabel: "Done",
                                    Elapsed: sw.Elapsed,
                                    StatusMessage: $"Done! 100% match verified in {round - 1} round(s) ({sw.Elapsed.TotalSeconds:F1}s)."));
                                return;
                            }

                            speedScale = Math.Min(2.0, 1.0 + (round - 1) * 0.25);
                            int strokesCount = roundTasks.Sum(t => t.Strokes.Count);
                            Report($"Round {round}/{maxRounds}",
                                $"Round {round}/{maxRounds}: Correcting {diffPx} pixels ({strokesCount} strokes)...",
                                0, strokesCount);
                        }
                    }

                    totalInRound = roundTasks.Sum(t => t.Strokes.Count);
                    completedInRound = 0;
                    prevSmm2Strokes.Clear();

                    if (totalInRound == 0)
                    {
                        break;
                    }

                    int curTapDown = (int)Math.Round(tapDown * speedScale);
                    int curTapPost = (int)Math.Round(tapPost * speedScale);
                    int curDown = (int)Math.Round(downMs * speedScale);
                    int curMove = (int)Math.Round(moveMs * speedScale);
                    int curPost = (int)Math.Round(postMs * speedScale);

                    foreach (PrinterColorTask task in roundTasks)
                    {
                        ct.ThrowIfCancellationRequested();
                        WaitIfPaused($"Round {round}/{maxRounds}", sw, completedInRound, totalInRound, ct);

                        if (plan.Preset == PrinterGamePreset.Splatoon3)
                        {
                            if (task.IsEraser)
                            {
                                Report($"Round {round}/{maxRounds}", $"Round {round}/{maxRounds}: Selecting small eraser...", completedInRound, totalInRound);
                                await VirtualTouchPointer.TapAsync(SplatoonEraserSmall.X, SplatoonEraserSmall.Y, 90, 260, ct);
                            }
                            else
                            {
                                Report($"Round {round}/{maxRounds}", $"Round {round}/{maxRounds}: Selecting small pen...", completedInRound, totalInRound);
                                await VirtualTouchPointer.TapAsync(SplatoonPenSmall.X, SplatoonPenSmall.Y, 90, 260, ct);
                            }
                        }
                        else
                        {
                            if (task.IsEraser)
                            {
                                Report($"Round {round}/{maxRounds}", $"Round {round}/{maxRounds}: Selecting 1px eraser...", completedInRound, totalInRound);
                                await VirtualTouchPointer.TapAsync(Smm2EraserSmallX, Smm2EraserSmallY, 90, 220, ct);
                            }
                            else if (task.PaletteIndex is int palIdx && palIdx >= 0 && palIdx < PrinterImageProcessor.Smm2Palette.Length)
                            {
                                Smm2ColorEntry color = PrinterImageProcessor.Smm2Palette[palIdx];
                                Report($"Round {round}/{maxRounds}", $"Round {round}/{maxRounds}: Selecting {color.DisplayName}...", completedInRound, totalInRound);
                                await VirtualTouchPointer.TapAsync(Smm2PenSmallX, Smm2PenSmallY, 70, 140, ct);
                                await VirtualTouchPointer.TapAsync(color.TouchX, color.TouchY, 90, 220, ct);
                            }
                        }

                        foreach (PrinterStroke stroke in task.Strokes)
                        {
                            ct.ThrowIfCancellationRequested();
                            WaitIfPaused($"Round {round}/{maxRounds}", sw, completedInRound, totalInRound, ct);

                            if (plan.Preset == PrinterGamePreset.Smm2)
                            {
                                int cIdx = task.IsEraser ? PrinterImageProcessor.Smm2WhiteIndex : (task.PaletteIndex ?? -1);
                                prevSmm2Strokes.Add((stroke.Row, stroke.ColStart, stroke.ColEnd, cIdx));
                            }

                            (float x0, float y0) = CellToTouch(plan.Preset, splatoonGeom, stroke.Row, stroke.ColStart, smm2RowOffset);
                            (float x1, float y1) = CellToTouch(plan.Preset, splatoonGeom, stroke.Row, stroke.ColEnd, smm2RowOffset);

                            if (stroke.ColStart == stroke.ColEnd)
                            {
                                await VirtualTouchPointer.TapAsync(x0, y0, curTapDown, curTapPost, ct);
                                lastTouch = (x0, y0);
                            }
                            else
                            {
                                await VirtualTouchPointer.StrokeAsync(x0, y0, x1, y1, curDown, curMove, curPost, ct);
                                lastTouch = (x1, y1);
                            }

                            completedInRound++;
                            if (completedInRound == 1 || completedInRound % 10 == 0 || completedInRound == totalInRound)
                            {
                                Report($"Round {round}/{maxRounds}",
                                    $"Round {round}/{maxRounds} · {task.Label}: {completedInRound}/{totalInRound} strokes",
                                    completedInRound, totalInRound);
                            }
                        }
                    }
                }

                Logger.Info?.Print(LogClass.Application,
                    $"[OpenJinx][PostPrinter] Finished {plan.Preset} print in {sw.Elapsed.TotalSeconds:F1}s.");

                ProgressChanged?.Invoke(new PrinterProgress(
                    Running: false,
                    Paused: false,
                    CompletedStrokes: totalInRound,
                    TotalStrokes: Math.Max(1, totalInRound),
                    CurrentTaskLabel: "Done",
                    Elapsed: sw.Elapsed,
                    StatusMessage: $"Done! Finished in {sw.Elapsed.TotalSeconds:F1}s."));
            }
            catch (OperationCanceledException)
            {
                Logger.Info?.Print(LogClass.Application, "[OpenJinx][PostPrinter] Cancelled by user.");

                ProgressChanged?.Invoke(new PrinterProgress(
                    Running: false,
                    Paused: false,
                    CompletedStrokes: completedInRound,
                    TotalStrokes: Math.Max(1, totalInRound),
                    CurrentTaskLabel: "Stopped",
                    Elapsed: sw.Elapsed,
                    StatusMessage: $"Stopped at {completedInRound}/{totalInRound} strokes."));
            }
            catch (Exception ex)
            {
                Logger.Warning?.Print(LogClass.Application, $"[OpenJinx][PostPrinter] Error: {ex.Message}");

                ProgressChanged?.Invoke(new PrinterProgress(
                    Running: false,
                    Paused: false,
                    CompletedStrokes: completedInRound,
                    TotalStrokes: Math.Max(1, totalInRound),
                    CurrentTaskLabel: "Error",
                    Elapsed: sw.Elapsed,
                    StatusMessage: $"Error: {ex.Message}"));
            }
            finally
            {
                VirtualTouchPointer.EndSession();
                lock (_lock)
                {
                    _running = false;
                    _paused = false;
                    _cts?.Dispose();
                    _cts = null;
                }
            }
        }

        private static List<PrinterColorTask> BuildSplatoonDiffTasks(bool[,] target, bool[,] actual, out int missingPx, out int extraPx)
        {
            int h = target.GetLength(0);
            int w = target.GetLength(1);
            List<PrinterStroke> missingStrokes = [];
            List<PrinterStroke> extraStrokes = [];
            missingPx = 0;
            extraPx = 0;

            for (int y = 0; y < h; y++)
            {
                int x = 0;
                while (x < w)
                {
                    if (!(target[y, x] && !actual[y, x]))
                    {
                        x++;
                        continue;
                    }

                    int x0 = x;
                    while (x < w && target[y, x] && !actual[y, x])
                    {
                        missingPx++;
                        x++;
                    }

                    missingStrokes.Add(new PrinterStroke(y, x0, x - 1));
                }

                x = 0;
                while (x < w)
                {
                    if (!(!target[y, x] && actual[y, x]))
                    {
                        x++;
                        continue;
                    }

                    int x0 = x;
                    while (x < w && !target[y, x] && actual[y, x])
                    {
                        extraPx++;
                        x++;
                    }

                    extraStrokes.Add(new PrinterStroke(y, x0, x - 1));
                }
            }

            List<PrinterColorTask> tasks = [];
            if (extraStrokes.Count > 0)
            {
                tasks.Add(new PrinterColorTask("Eraser (correction)", null, IsEraser: true, extraStrokes));
            }

            if (missingStrokes.Count > 0)
            {
                tasks.Add(new PrinterColorTask("Black Ink (correction)", null, IsEraser: false, missingStrokes));
            }

            return tasks;
        }

        private static List<PrinterColorTask> BuildSmm2DiffTasks(int[,] target, int[,] actual, out int diffPx)
        {
            int h = target.GetLength(0);
            int w = target.GetLength(1);
            diffPx = 0;

            bool[,] pending = new bool[h, w];
            int[] missingByColor = new int[PrinterImageProcessor.Smm2Palette.Length];

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (actual[y, x] >= 0 && actual[y, x] != target[y, x])
                    {
                        pending[y, x] = true;
                        missingByColor[target[y, x]]++;
                        diffPx++;
                    }
                }
            }

            List<PrinterColorTask> tasks = [];

            // Erase pixels that should be white first.
            if (missingByColor[PrinterImageProcessor.Smm2WhiteIndex] > 0)
            {
                List<PrinterStroke> eraseRuns = [];
                for (int y = 0; y < h; y++)
                {
                    int x = 0;
                    while (x < w)
                    {
                        if (!(target[y, x] == PrinterImageProcessor.Smm2WhiteIndex && pending[y, x]))
                        {
                            x++;
                            continue;
                        }

                        int x0 = x;
                        while (x < w && target[y, x] == PrinterImageProcessor.Smm2WhiteIndex && pending[y, x])
                        {
                            x++;
                        }

                        eraseRuns.Add(new PrinterStroke(y, x0, x - 1));
                    }
                }

                if (eraseRuns.Count > 0)
                {
                    tasks.Add(new PrinterColorTask("Eraser", null, IsEraser: true, eraseRuns));
                }
            }

            // Draw remaining colors largest-first, crossing over pending pixels of later colors.
            List<int> order = Enumerable.Range(0, PrinterImageProcessor.Smm2Palette.Length)
                .Where(k => k != PrinterImageProcessor.Smm2WhiteIndex && missingByColor[k] > 0)
                .OrderByDescending(k => missingByColor[k])
                .ToList();

            for (int i = 0; i < order.Count; i++)
            {
                int colorIdx = order[i];
                HashSet<int> laterColors = order.Skip(i + 1).ToHashSet();
                List<PrinterStroke> runs = [];

                for (int y = 0; y < h; y++)
                {
                    int x = 0;
                    while (x < w)
                    {
                        if (target[y, x] != colorIdx)
                        {
                            x++;
                            continue;
                        }

                        int start = x;
                        int lastOwn = x;
                        bool hasPending = false;
                        while (x < w && (target[y, x] == colorIdx || (pending[y, x] && laterColors.Contains(target[y, x]))))
                        {
                            if (target[y, x] == colorIdx)
                            {
                                lastOwn = x;
                                hasPending |= pending[y, x];
                            }

                            x++;
                        }

                        if (hasPending)
                        {
                            runs.Add(new PrinterStroke(y, start, lastOwn));
                        }

                        x = lastOwn + 1;
                    }
                }

                if (runs.Count > 0)
                {
                    tasks.Add(new PrinterColorTask(PrinterImageProcessor.Smm2Palette[colorIdx].DisplayName, colorIdx, IsEraser: false, runs));
                }
            }

            return tasks;
        }

        private static void WaitIfPaused(string label, Stopwatch sw, int completed, int total, CancellationToken ct)
        {
            if (!_pauseGate.IsSet)
            {
                ProgressChanged?.Invoke(new PrinterProgress(
                    Running: true,
                    Paused: true,
                    CompletedStrokes: completed,
                    TotalStrokes: Math.Max(1, total),
                    CurrentTaskLabel: label,
                    Elapsed: sw.Elapsed,
                    StatusMessage: $"Paused at {completed}/{total} strokes."));

                _pauseGate.Wait(ct);
            }
        }

        private static int AdjustSmm2RowOffsets(
            int[,] target,
            int[,] actual,
            List<(int Row, int ColStart, int ColEnd, int ColorIdx)> attempted,
            int[] rowOffset,
            int[] rowMissCount)
        {
            int h = target.GetLength(0);
            int w = target.GetLength(1);
            int[] attemptedPx = new int[h];
            int[] missedPx = new int[h];
            int[] spilledUp = new int[h];
            int[] spilledDown = new int[h];

            foreach ((int row, int c0, int c1, int colorIdx) in attempted)
            {
                if (row < 0 || row >= h || colorIdx < 0)
                {
                    continue;
                }

                int start = Math.Clamp(c0, 0, w - 1);
                int end = Math.Clamp(c1, 0, w - 1);
                for (int x = start; x <= end; x++)
                {
                    if (target[row, x] != colorIdx)
                    {
                        continue;
                    }

                    attemptedPx[row]++;
                    if (actual[row, x] >= 0 && actual[row, x] != colorIdx)
                    {
                        missedPx[row]++;
                        if (row > 0 && actual[row - 1, x] == colorIdx && target[row - 1, x] != colorIdx)
                        {
                            spilledUp[row]++;
                        }

                        if (row + 1 < h && actual[row + 1, x] == colorIdx && target[row + 1, x] != colorIdx)
                        {
                            spilledDown[row]++;
                        }
                    }
                }
            }

            int[] fallbackCycle = [1, -1, 2, -2, 0];
            int adjusted = 0;

            for (int r = 0; r < h; r++)
            {
                if (attemptedPx[r] == 0 || missedPx[r] * 10 < attemptedPx[r] * 4)
                {
                    continue;
                }

                if (spilledUp[r] > spilledDown[r])
                {
                    rowOffset[r] = Math.Clamp(rowOffset[r] + 1, -2, 2);
                }
                else if (spilledDown[r] > spilledUp[r])
                {
                    rowOffset[r] = Math.Clamp(rowOffset[r] - 1, -2, 2);
                }
                else
                {
                    // Stroke landed on an adjacent row that already had the same color: cycle offsets (+1 first).
                    int step = rowMissCount[r]++;
                    rowOffset[r] = fallbackCycle[step % fallbackCycle.Length];
                }

                adjusted++;
            }

            return adjusted;
        }

        private static (float X, float Y) CellToTouch(
            PrinterGamePreset preset,
            SplatoonCanvasGeometry? splatoonGeom,
            int row,
            int col,
            int[] smm2RowOffset)
        {
            if (preset == PrinterGamePreset.Splatoon3)
            {
                if (splatoonGeom.HasValue)
                {
                    return splatoonGeom.Value.CellToTouch1280(row, col);
                }

                const float scale = 1280f / 1920f;
                return (
                    (310.65f + (col + 0.5f) * 4.0625f) * scale,
                    (289.62f + (row + 0.5f) * 4.0625f) * scale);
            }

            int yOff = (smm2RowOffset != null && row >= 0 && row < smm2RowOffset.Length) ? smm2RowOffset[row] : 0;
            return (
                Smm2TouchX0 + col * 2f,
                Smm2TouchY0 + row * 2f + yOff);
        }
    }
}
