using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using AudioMatcher.Database;
using AudioMatcher.Hashing;
using AudioMatcher.Matching;
using AudioMatcher.Media;
using AudioMatcher.Transform;

namespace AudioMatcher
{
    // Desktop UI for AudioMatcher
    public class MainForm : Form
    {
        private readonly AudioDecoder decoder = new();
        private readonly AudioAnalyzer analyzer = new();
        private readonly CombinatorialHasher hasher = new();
        private readonly TrackMatcher matcher = new();
        private readonly FingerprintDatabase db = new();
        private readonly MicrophoneRecorder mic = new();

        // UI elements and controls
        private Button btnIngest;
        private Button btnListen;
        private Button btnSnippet;
        private Label lblResult;
        private TextBox txtLog;

        public MainForm()
        {
            // Window properties
            Text = "AudioMatcher";
            Size = new Size(540, 400);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            BackColor = Color.FromArgb(24, 26, 32);
            ForeColor = Color.White;

            // Buttons for the three actions in the program
            btnIngest = CreateButton("Ingest .wav File", 20, 20, Color.FromArgb(45, 110, 220));
            btnListen = CreateButton("Listen (Mic 10s)", 185, 20, Color.FromArgb(35, 165, 95));
            btnSnippet = CreateButton("Test File Snippet", 350, 20, Color.FromArgb(110, 85, 210));

            // Displays result after action
            lblResult = new Label
            {
                Text = "Ready.",
                Location = new Point(20, 75),
                Size = new Size(485, 45),
                Font = new Font("Segoe UI", 11, FontStyle.Bold),
                ForeColor = Color.FromArgb(120, 220, 255)
            };

            // Log box for context and info
            txtLog = new TextBox
            {
                Location = new Point(20, 130),
                Size = new Size(485, 210),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.FromArgb(15, 17, 21),
                ForeColor = Color.LightGray,
                Font = new Font("Consolas", 9.5f),
                BorderStyle = BorderStyle.FixedSingle
            };

            // Button clicks have their own asynchronous event handlers
            btnIngest.Click += async (s, e) => await IngestFileAsync();
            btnListen.Click += async (s, e) => await ListenMicAsync();
            btnSnippet.Click += async (s, e) => await TestSnippetAsync();

            // Controls added to form
            Controls.AddRange(new Control[] { btnIngest, btnListen, btnSnippet, lblResult, txtLog });
        }

        // Method for creating buttons with a consistent style
        private Button CreateButton(string text, int x, int y, Color bg)
        {
            return new Button
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(155, 40),
                FlatStyle = FlatStyle.Flat,
                BackColor = bg,
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
        }

        // Disables or re-enables action buttons while a task runs in the background
        private void SetButtonsEnabled(bool enabled)
        {
            btnIngest.Enabled = enabled;
            btnListen.Enabled = enabled;
            btnSnippet.Enabled = enabled;
        }

        // Thread-safe log append helper
        private void Log(string message)
        {
            if (txtLog.InvokeRequired)
                Invoke(() => txtLog.AppendText(message + Environment.NewLine));
            else
                txtLog.AppendText(message + Environment.NewLine);
        }

        // Logs the match outcome with an explanation of the cluster score
        private void LogMatchSummary(string songName, int score, int queryHashes, long elapsedMs)
        {
            string confidence = score switch
            {
                >= 500 => "Very High (clean alignment)",
                >= 100 => "High (strong time-offset cluster)",
                >= 30 => "Moderate (noisy/partial alignment)",
                _ => "Low (likely random collisions / no match)"
            };

            string summary = $"Best Match: {songName} | Score: {score}";
            Invoke(() => lblResult.Text = summary);

            Log($"[RESULT] {summary}");
            Log($"[SCORE]  {score} pts from {queryHashes:N0} hashes ({elapsedMs} ms)");
            Log("         Score = aligned offset hits (+2 exact, +1 +/-1 frame).");
            Log($"[CONF]   {confidence}");
            Log("");
        }

        // Scales the recorded audio so the sample reaches targetPeak (default 0.9) to
        // avoid clipping and lift quiet mic recordings into the range of saved .wav files
        private float[] NormalizeAudio(float[] samples, float targetPeak = 0.9f)
        {
            float maxAmp = 0f;
            for (int i = 0; i < samples.Length; i++)
            {
                float abs = Math.Abs(samples[i]);
                if (abs > maxAmp) maxAmp = abs;
            }

            // Avoid dividing by 0 if recording is silent
            if (maxAmp < 0.0001f) return samples;

            float scale = targetPeak / maxAmp;
            float[] normalized = new float[samples.Length];
            for (int i = 0; i < samples.Length; i++)
            {
                normalized[i] = samples[i] * scale;
            }

            return normalized;
        }

        // Async method to ingest a .wav file, generate fingerprints, and store them in SQLite
        private async Task IngestFileAsync()
        {
            using var dialog = new OpenFileDialog { Filter = "WAV Files (*.wav)|*.wav" };
            if (dialog.ShowDialog() != DialogResult.OK) return;

            string filePath = dialog.FileName;
            string songName = Path.GetFileNameWithoutExtension(filePath);

            SetButtonsEnabled(false);
            lblResult.Text = $"Ingesting {songName}...";
            Log($"--- Ingest: {songName}.wav ---");

            try
            {
                await Task.Run(() =>
                {
                    var sw = Stopwatch.StartNew();

                    AudioData audio = decoder.ReadAudioFile(filePath);
                    if (audio == null)
                    {
                        Log("[ERR] Could not decode .wav file.");
                        return;
                    }

                    double durationSec = (double)audio.Samples.Length / audio.SampleRate;
                    Log($"[MEDIA] Decoded {durationSec:F1}s @ {audio.SampleRate} Hz (mono).");

                    var frames = analyzer.CreateFrames(audio.Samples);
                    var spectrogram = new List<double[]>(frames.Count);
                    foreach (var frame in frames)
                        spectrogram.Add(analyzer.ProcessFramesFFT(frame));

                    var peaks = analyzer.GetFrequencyPeaks(spectrogram);
                    var fingerprints = hasher.GenerateFingerprints(peaks);

                    Log($"[DSP]   {frames.Count:N0} frames -> {peaks.Count:N0} peaks -> {fingerprints.Count:N0} hashes.");

                    db.AddTrack(songName, fingerprints);
                    sw.Stop();

                    Log($"[DB]    Committed {fingerprints.Count:N0} hashes to SQLite ({sw.ElapsedMilliseconds} ms).");
                    Log("");
                    Invoke(() => lblResult.Text = $"Ingested: {songName} ({fingerprints.Count:N0} hashes)");
                });
            }
            catch (Exception ex)
            {
                Log($"[ERR] Ingestion failed: {ex.Message}");
                lblResult.Text = "Ingestion failed.";
            }
            finally
            {
                SetButtonsEnabled(true);
            }
        }

        // Records 10s of live mic audio and searches the database for a match
        private async Task ListenMicAsync()
        {
            SetButtonsEnabled(false);
            lblResult.Text = "Listening for 10 seconds... Play the song!";
            Log("--- Live Mic Recognition ---");
            Log("[MIC]   Recording 10s @ 44100 Hz...");

            try
            {
                await Task.Run(() =>
                {
                    float[] recorded = mic.Record(10, 44100);
                    if (recorded == null || recorded.Length == 0)
                    {
                        Log("[ERR] No audio captured from microphone.");
                        return;
                    }

                    var sw = Stopwatch.StartNew();
                    Invoke(() => lblResult.Text = "Analyzing live recording...");

                    // Boost quiet mic audio to match .wav loudness levels before FFT
                    recorded = NormalizeAudio(recorded, 0.9f);
                    Log("[DSP]   Normalized mic buffer to 0.9 peak.");

                    var frames = analyzer.CreateFrames(recorded);
                    var spectrogram = new List<double[]>(frames.Count);
                    foreach (var frame in frames)
                        spectrogram.Add(analyzer.ProcessFramesFFT(frame));

                    var peaks = analyzer.GetFrequencyPeaks(spectrogram);
                    var fingerprints = hasher.GenerateFingerprints(peaks);

                    Log($"[DSP]   {peaks.Count:N0} peaks -> {fingerprints.Count:N0} query hashes.");
                    if (fingerprints.Count == 0)
                    {
                        Log("[RESULT] No usable peaks found (audio too quiet/silent).");
                        Log("");
                        Invoke(() => lblResult.Text = "No audio detected.");
                        return;
                    }

                    Log("[DB]    Searching SQLite for time-aligned matches...");
                    var result = matcher.FindBestMatch(fingerprints, db);
                    sw.Stop();

                    LogMatchSummary(result.SongName, result.Score, fingerprints.Count, sw.ElapsedMilliseconds);
                });
            }
            catch (Exception ex)
            {
                Log($"[ERR] Microphone capture failed: {ex.Message}");
                lblResult.Text = "Microphone error.";
            }
            finally
            {
                SetButtonsEnabled(true);
            }
        }

        // Slices a clean 8s clip (30s-38s) from a .wav file to benchmark algorithm alignment
        private async Task TestSnippetAsync()
        {
            using var dialog = new OpenFileDialog { Filter = "WAV Files (*.wav)|*.wav" };
            if (dialog.ShowDialog() != DialogResult.OK) return;

            string filePath = dialog.FileName;
            string songName = Path.GetFileNameWithoutExtension(filePath);

            SetButtonsEnabled(false);
            lblResult.Text = "Testing 8s snippet...";
            Log($"--- Snippet Test: {songName}.wav (30s-38s) ---");

            try
            {
                await Task.Run(() =>
                {
                    var sw = Stopwatch.StartNew();

                    AudioData audio = decoder.ReadAudioFile(filePath);
                    if (audio == null)
                    {
                        Log("[ERR] Could not decode .wav file.");
                        return;
                    }

                    int startIndex = audio.SampleRate * 30;
                    int length = audio.SampleRate * 8;

                    if (startIndex + length > audio.Samples.Length)
                    {
                        Log("[WARN] File is too short for 30s-38s snippet (< 38s).");
                        Log("");
                        Invoke(() => lblResult.Text = "File too short for snippet test.");
                        return;
                    }

                    float[] snippet = new float[length];
                    Array.Copy(audio.Samples, startIndex, snippet, 0, length);

                    var frames = analyzer.CreateFrames(snippet);
                    var spectrogram = new List<double[]>(frames.Count);
                    foreach (var frame in frames)
                        spectrogram.Add(analyzer.ProcessFramesFFT(frame));

                    var peaks = analyzer.GetFrequencyPeaks(spectrogram);
                    var fingerprints = hasher.GenerateFingerprints(peaks);

                    Log($"[DSP]   {peaks.Count:N0} peaks -> {fingerprints.Count:N0} snippet hashes.");
                    Log("[DB]    Querying SQLite for aligned clusters...");

                    var result = matcher.FindBestMatch(fingerprints, db);
                    sw.Stop();

                    LogMatchSummary(result.SongName, result.Score, fingerprints.Count, sw.ElapsedMilliseconds);
                });
            }
            catch (Exception ex)
            {
                Log($"[ERR] Snippet test failed: {ex.Message}");
                lblResult.Text = "Snippet test failed.";
            }
            finally
            {
                SetButtonsEnabled(true);
            }
        }
    }
}