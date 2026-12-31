using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Ryujinx.Ava.Systems.PostPrinter;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Ryujinx.Ava.UI.Windows
{
    public partial class PostPrinterWindow : Window
    {
        private static PostPrinterWindow _instance;

        private byte[] _sourceImageBytes;
        private Bitmap _originalBitmap;
        private Bitmap _processedBitmap;
        private PrinterProcessedResult _currentResult;
        private bool _suppressUpdates;

        private static readonly (PrinterDetectorMode Mode, string Label)[] SplatoonDetectors =
        [
            (PrinterDetectorMode.SplatoonFloydSteinberg, "Floyd–Steinberg (Perceptual L*)"),
            (PrinterDetectorMode.SplatoonAtkinson,       "Atkinson (Crisp, fewer strokes)"),
            (PrinterDetectorMode.SplatoonBayer8,         "Ordered Bayer 8×8 (Halftone)"),
            (PrinterDetectorMode.SplatoonHardThreshold,  "Hard Threshold (1-bit Lineart)"),
            (PrinterDetectorMode.SplatoonSobelEdges,     "Edge / Lineart Detector (Sobel)"),
        ];

        private static readonly (PrinterDetectorMode Mode, string Label)[] Smm2Detectors =
        [
            (PrinterDetectorMode.Smm2SolidCielab,    "Solid CIELAB (4× + Reference Tones)"),
            (PrinterDetectorMode.Smm2FloydSteinberg, "Floyd–Steinberg (Linear + CIELAB)"),
            (PrinterDetectorMode.Smm2Atkinson,       "Atkinson (Linear + CIELAB)"),
            (PrinterDetectorMode.Smm2Bayer8,         "Ordered Bayer 8×8 (2-Color Mix)"),
            (PrinterDetectorMode.Smm2RgbNearest,     "Pure RGB Nearest"),
        ];

        public static void Open(Window owner)
        {
            if (_instance != null)
            {
                _instance.Activate();
                return;
            }

            PostPrinterWindow win = new();
            _instance = win;
            win.Closed += (_, _) => _instance = null;
            if (owner != null)
            {
                win.Show(owner);
            }
            else
            {
                win.Show();
            }
        }

        public PostPrinterWindow()
        {
            InitializeComponent();

            _suppressUpdates = true;
            PresetCombo.SelectedIndex = 0;
            FitCombo.SelectedIndex = 0;
            foreach (Smm2ColorEntry color in PrinterImageProcessor.Smm2Palette)
            {
                Smm2BackgroundCombo.Items.Add(color.DisplayName);
            }

            Smm2BackgroundCombo.SelectedIndex = PrinterImageProcessor.Smm2WhiteIndex;
            PopulateDetectors(PrinterGamePreset.Splatoon3);
            _suppressUpdates = false;

            ImportButton.Click += async (_, _) => await ImportImageAsync();
            PresetCombo.SelectionChanged += (_, _) => OnPresetChanged();
            DetectorCombo.SelectionChanged += (_, _) => ReprocessPreview();
            FitCombo.SelectionChanged += (_, _) => ReprocessPreview();
            ThresholdSlider.PropertyChanged += (_, e) =>
            {
                if (e.Property == Slider.ValueProperty)
                {
                    ThresholdValueText.Text = ((int)Math.Round(ThresholdSlider.Value)).ToString();
                    ReprocessPreview();
                }
            };
            RoundsSlider.PropertyChanged += (_, e) =>
            {
                if (e.Property == Slider.ValueProperty)
                {
                    RoundsValueText.Text = ((int)Math.Round(RoundsSlider.Value)).ToString();
                }
            };
            InvertCheck.IsCheckedChanged += (_, _) => ReprocessPreview();
            PixelArtCheck.IsCheckedChanged += (_, _) => ReprocessPreview();
            Smm2BackgroundCombo.SelectionChanged += (_, _) => ReprocessPreview();
            Smm2LayeredCheck.IsCheckedChanged += (_, _) => ReprocessPreview();
            SpeedCombo.SelectionChanged += (_, _) => UpdateStatsText();
            ShowOriginalCheck.IsCheckedChanged += (_, _) => UpdateDisplayedPreview();

            StartButton.Click += OnStartClick;
            PauseButton.Click += OnPauseClick;
            StopButton.Click += OnStopClick;

            PostPrinterService.ProgressChanged += OnProgressChanged;
            DragDrop.SetAllowDrop(this, true);
            AddHandler(DragDrop.DropEvent, OnFileDrop);
            Closed += (_, _) =>
            {
                PostPrinterService.ProgressChanged -= OnProgressChanged;
                _originalBitmap?.Dispose();
                _processedBitmap?.Dispose();
            };

            UpdateButtonStates(PostPrinterService.IsRunning, PostPrinterService.IsPaused);
        }

        private PrinterGamePreset SelectedPreset =>
            PresetCombo.SelectedIndex == 1 ? PrinterGamePreset.Smm2 : PrinterGamePreset.Splatoon3;

        private void PopulateDetectors(PrinterGamePreset preset)
        {
            _suppressUpdates = true;
            DetectorCombo.Items.Clear();
            var list = preset == PrinterGamePreset.Smm2 ? Smm2Detectors : SplatoonDetectors;
            foreach ((_, string label) in list)
            {
                DetectorCombo.Items.Add(label);
            }

            DetectorCombo.SelectedIndex = 0;
            SplatoonOptionsPanel.IsVisible = preset == PrinterGamePreset.Splatoon3;
            Smm2OptionsPanel.IsVisible = preset == PrinterGamePreset.Smm2;
            CanvasSizeBadge.Text = preset == PrinterGamePreset.Smm2 ? "320×180 (17 colors)" : "320×120 (1-bit)";
            _suppressUpdates = false;
        }

        private void OnPresetChanged()
        {
            if (_suppressUpdates)
            {
                return;
            }

            PopulateDetectors(SelectedPreset);
            ReprocessPreview();
        }

        private async Task ImportImageAsync()
        {
            IStorageFile file = null;
            string fallbackPath = null;

            try
            {
                IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "Select an image to draw",
                    AllowMultiple = false,
                    FileTypeFilter =
                    [
                        new FilePickerFileType("Images")
                        {
                            Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp"],
                        },
                    ],
                });

                file = files.FirstOrDefault();
            }
            catch (Exception ex)
            {
                // On Linux AppImages/FUSE, xdg-desktop-portal can reject the D-Bus call with
                // AccessDenied ("Unable to open /proc/<pid>/root"). Fall back to zenity/kdialog.
                if (OperatingSystem.IsLinux())
                {
                    fallbackPath = await TryLinuxFallbackFilePickerAsync();
                    if (fallbackPath == null)
                    {
                        StatusText.Text = "File picker unavailable via portal — drag and drop an image onto this window instead.";
                        return;
                    }
                }
                else
                {
                    StatusText.Text = $"Could not open file picker: {ex.Message}";
                    return;
                }
            }

            if (file == null && string.IsNullOrEmpty(fallbackPath))
            {
                return;
            }

            try
            {
                byte[] bytes;
                if (file != null)
                {
                    await using Stream stream = await file.OpenReadAsync();
                    using MemoryStream ms = new();
                    await stream.CopyToAsync(ms);
                    bytes = ms.ToArray();
                }
                else
                {
                    bytes = await File.ReadAllBytesAsync(fallbackPath);
                }

                LoadSourceImage(bytes);
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Could not load image: {ex.Message}";
            }
        }

        private async void OnFileDrop(object sender, DragEventArgs e)
        {
            try
            {
                IStorageItem item = e.DataTransfer.TryGetFiles()?.FirstOrDefault();
                if (item is IStorageFile droppedFile)
                {
                    await using Stream stream = await droppedFile.OpenReadAsync();
                    using MemoryStream ms = new();
                    await stream.CopyToAsync(ms);
                    LoadSourceImage(ms.ToArray());
                }
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Could not load dropped image: {ex.Message}";
            }
        }

        private void LoadSourceImage(byte[] bytes)
        {
            _sourceImageBytes = bytes;
            _originalBitmap?.Dispose();
            _originalBitmap = new Bitmap(new MemoryStream(_sourceImageBytes));
            ReprocessPreview();
        }

        private static async Task<string> TryLinuxFallbackFilePickerAsync()
        {
            (string exe, string[] args)[] candidates =
            [
                ("zenity", ["--file-selection", "--title=Select an image to draw", "--file-filter=Images | *.png *.jpg *.jpeg *.webp *.bmp"]),
                ("kdialog", ["--getopenfilename", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "*.png *.jpg *.jpeg *.webp *.bmp|Images"]),
            ];

            foreach ((string exe, string[] args) in candidates)
            {
                try
                {
                    ProcessStartInfo psi = new(exe)
                    {
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    };
                    foreach (string arg in args)
                    {
                        psi.ArgumentList.Add(arg);
                    }

                    using Process proc = Process.Start(psi);
                    if (proc == null)
                    {
                        continue;
                    }

                    string output = (await proc.StandardOutput.ReadToEndAsync()).Trim();
                    await proc.WaitForExitAsync();

                    if (proc.ExitCode == 0 && !string.IsNullOrEmpty(output) && File.Exists(output))
                    {
                        return output;
                    }

                    // User cancelled the dialog cleanly (don't try the next tool).
                    if (proc.ExitCode == 1)
                    {
                        return string.Empty;
                    }
                }
                catch
                {
                    // Tool not installed; try next candidate.
                }
            }

            return null;
        }

        private PrinterProcessOptions BuildOptions()
        {
            PrinterGamePreset preset = SelectedPreset;
            var detectors = preset == PrinterGamePreset.Smm2 ? Smm2Detectors : SplatoonDetectors;
            int detIdx = Math.Clamp(DetectorCombo.SelectedIndex, 0, detectors.Length - 1);

            PrinterFitMode fit = FitCombo.SelectedIndex switch
            {
                1 => PrinterFitMode.Cover,
                2 => PrinterFitMode.Stretch,
                _ => PrinterFitMode.Contain,
            };

            return new PrinterProcessOptions
            {
                Preset = preset,
                Detector = detectors[detIdx].Mode,
                Fit = fit,
                Threshold = (int)Math.Round(ThresholdSlider.Value),
                Invert = InvertCheck.IsChecked == true,
                PixelArtNearest = PixelArtCheck.IsChecked == true,
                Smm2BackgroundIndex = Math.Clamp(Smm2BackgroundCombo.SelectedIndex, 0, PrinterImageProcessor.Smm2Palette.Length - 1),
                Smm2LayeredOptimization = Smm2LayeredCheck.IsChecked != false,
            };
        }

        private void ReprocessPreview()
        {
            if (_suppressUpdates || _sourceImageBytes == null)
            {
                return;
            }

            try
            {
                PrinterProcessOptions options = BuildOptions();
                PrinterProcessedResult result = PrinterImageProcessor.Process(_sourceImageBytes, options);
                _currentResult = result;

                _processedBitmap?.Dispose();
                _processedBitmap = new Bitmap(new MemoryStream(result.PreviewPng));

                EmptyPreviewText.IsVisible = false;
                UpdateDisplayedPreview();
                UpdateStatsText();
                UpdateButtonStates(PostPrinterService.IsRunning, PostPrinterService.IsPaused);
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Preview error: {ex.Message}";
            }
        }

        private void UpdateStatsText()
        {
            PrinterProcessedResult result = _currentResult;
            if (result == null)
            {
                return;
            }

            double secPerStroke = SpeedCombo.SelectedIndex switch
            {
                0 => 0.085,
                2 => 0.24,
                _ => 0.145,
            };
            int estSeconds = (int)Math.Round(result.TotalStrokes * secPerStroke);
            string eta = estSeconds >= 60 ? $"{estSeconds / 60}m {estSeconds % 60}s" : $"{estSeconds}s";
            string colorInfo = result.Preset == PrinterGamePreset.Smm2
                ? $" · {result.Tasks.Count} color(s)"
                : string.Empty;

            StatsText.Text = $"{result.Width}×{result.Height} · {result.InkPixelCount:N0} pixels · {result.TotalStrokes:N0} strokes{colorInfo} · est. ~{eta}";
        }

        private void UpdateDisplayedPreview()
        {
            PreviewImage.Source = ShowOriginalCheck.IsChecked == true
                ? _originalBitmap
                : _processedBitmap;
        }

        private void OnStartClick(object sender, RoutedEventArgs e)
        {
            if (_currentResult == null || _currentResult.TotalStrokes == 0)
            {
                return;
            }

            if (RyujinxApp.MainWindow?.ViewModel?.IsGameRunning != true)
            {
                StatusText.Text = "No game is running. Launch Splatoon 3/2 or SMM2 and open the drawing editor first.";
                return;
            }

            PrinterSpeedProfile speed = SpeedCombo.SelectedIndex switch
            {
                0 => PrinterSpeedProfile.Fast,
                2 => PrinterSpeedProfile.Slow,
                _ => PrinterSpeedProfile.Normal,
            };

            bool clearFirst = ClearCanvasCheck.IsChecked == true;
            int maxRounds = (int)Math.Round(RoundsSlider.Value);
            PrintProgressBar.Maximum = Math.Max(1, _currentResult.TotalStrokes);
            PrintProgressBar.Value = 0;

            _ = PostPrinterService.StartAsync(_currentResult, speed, clearFirst, maxRounds);
            UpdateButtonStates(running: true, paused: false);
        }

        private void OnPauseClick(object sender, RoutedEventArgs e)
        {
            PostPrinterService.TogglePause();
            UpdateButtonStates(PostPrinterService.IsRunning, PostPrinterService.IsPaused);
        }

        private void OnStopClick(object sender, RoutedEventArgs e)
        {
            PostPrinterService.Stop();
            UpdateButtonStates(running: false, paused: false);
        }

        private void OnProgressChanged(PrinterProgress progress)
        {
            Dispatcher.UIThread.Post(() =>
            {
                PrintProgressBar.Maximum = Math.Max(1, progress.TotalStrokes);
                PrintProgressBar.Value = Math.Clamp(progress.CompletedStrokes, 0, progress.TotalStrokes);
                StatusText.Text = progress.StatusMessage;
                UpdateButtonStates(progress.Running, progress.Paused);
            });
        }

        private void UpdateButtonStates(bool running, bool paused)
        {
            StartButton.IsEnabled = !running && _currentResult is { TotalStrokes: > 0 };
            PauseButton.IsEnabled = running;
            PauseButton.Content = paused ? "Resume" : "Pause";
            StopButton.IsEnabled = running;
            ImportButton.IsEnabled = !running;
            PresetCombo.IsEnabled = !running;
            DetectorCombo.IsEnabled = !running;
        }
    }
}
