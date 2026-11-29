using System;
using System.Collections.Generic;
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

            // bUtton clicks have their own event handlers that are asynchronous
            btnIngest.Click += async (s, e) => await IngestFileAsync();
            btnListen.Click += async (s, e) => await ListenMicAsync();
            btnSnippet.Click += async (s, e) => await TestSnippetAsync();

            // Controls added to form
            Controls.AddRange(new Control[] { btnIngest, btnListen, btnSnippet, lblResult, txtLog });
        }

        // Method for creating buttons wotj certaom style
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

        // Disables and/or reenables actions buttons while a task is running in the background
        private void SetButtonsEnabled(bool enabled)
        {
            btnIngest.Enabled = enabled;
            btnListen.Enabled = enabled;
            btnSnippet.Enabled = enabled;
        }

        // Appends a line of text to log box text
        private void Log(string message)
        {
            txtLog.AppendText(message + Environment.NewLine);
        }

        // Scales the recorded audio so the sample reaches the targetPeak which is by default 0.9 to
        // avoid some noise clipping and helps quiet recordings get to the range of the saved files.
        private float[] NormalizeAudio(float[] samples, float targetPeak = 0.9f)
        {
            // find loudest sample in recording
            float maxAmp = 0f;
            for (int i = 0; i < samples.Length; i++)
            {
                float abs = Math.Abs(samples[i]);
                if (abs > maxAmp) maxAmp = abs;
            }

            // dont divide by 0 if recording is silent
            if (maxAmp < 0.0001f) return samples;

            // scale the samples as needed
            float scale = targetPeak / maxAmp;
            float[] normalized = new float[samples.Length];
            for (int i = 0; i < samples.Length; i++)
            {
                normalized[i] = samples[i] * scale;
            }

            return normalized;
        }

        // Async  method to ingest a .wav file and generate its fingerprint and store it
        private async Task IngestFileAsync()
        {
            using var dialog = new OpenFileDialog { Filter = "WAV Files (*.wav)|*.wav" };
            if (dialog.ShowDialog() != DialogResult.OK) return;

            string filePath = dialog.FileName;
            string songName = Path.GetFileNameWithoutExtension(filePath);

            SetButtonsEnabled(false);
            lblResult.Text = $"Ingesting {songName}...";
            Log($"Reading {songName}.wav...");

            // Run pipeline on backgreound thread to have UI responsive at all times
            await Task.Run(() =>
            {
                AudioData audio = decoder.ReadAudioFile(filePath);
                if (audio == null) return;

                var frames = analyzer.CreateFrames(audio.Samples);
                var spectrogram = new List<double[]>();
                foreach (var frame in frames)
                    spectrogram.Add(analyzer.ProcessFramesFFT(frame));

                var peaks = analyzer.GetFrequencyPeaks(spectrogram);
                var fingerprints = hasher.GenerateFingerprints(peaks);

                db.AddTrack(songName, fingerprints);

                // Invoke safely updates the UI back to the main thread
                Invoke(() =>
                {
                    Log($"Saved {fingerprints.Count} fingerprints for '{songName}'.");
                    lblResult.Text = $"Ingested: {songName}";
                });
            });

            SetButtonsEnabled(true);
        }

        // Method to record a 10 sec mic audio and search db for a match
        private async Task ListenMicAsync()
        {
            SetButtonsEnabled(false);
            lblResult.Text = "Listening for 10 seconds... Play the song!";
            Log("[MIC] Recording started (10s)...");

            await Task.Run(() =>
            {
                float[] recorded = mic.Record(10, 44100);
                if (recorded == null || recorded.Length == 0) return;

                // Boost quiet mic audio to match .wav loudness levels before FFT
                recorded = NormalizeAudio(recorded, 0.9f);

                var frames = analyzer.CreateFrames(recorded);
                var spectrogram = new List<double[]>();
                foreach (var frame in frames)
                    spectrogram.Add(analyzer.ProcessFramesFFT(frame));

                var peaks = analyzer.GetFrequencyPeaks(spectrogram);
                var fingerprints = hasher.GenerateFingerprints(peaks);

                Invoke(() => Log($"Searching database for {fingerprints.Count} live fingerprints..."));

                var result = matcher.FindBestMatch(fingerprints, db);

                Invoke(() =>
                {
                    string summary = $"Best Match: {result.SongName} | Score: {result.Score}";
                    Log(summary);
                    lblResult.Text = summary;
                });
            });

            SetButtonsEnabled(true);
        }

        // A test for algorithm and functionality's sake to be sure that they work and any failure is due to recording on hardware
        private async Task TestSnippetAsync()
        {
            using var dialog = new OpenFileDialog { Filter = "WAV Files (*.wav)|*.wav" };
            if (dialog.ShowDialog() != DialogResult.OK) return;

            string filePath = dialog.FileName;
            SetButtonsEnabled(false);
            lblResult.Text = "Testing 8s snippet...";

            await Task.Run(() =>
            {
                AudioData audio = decoder.ReadAudioFile(filePath);
                if (audio == null) return;

                int startIndex = audio.SampleRate * 30;
                int length = audio.SampleRate * 8;

                if (startIndex + length > audio.Samples.Length)
                {
                    Invoke(() => Log("File is too short for 30s-38s snippet."));
                    return;
                }

                float[] snippet = new float[length];
                Array.Copy(audio.Samples, startIndex, snippet, 0, length);

                var frames = analyzer.CreateFrames(snippet);
                var spectrogram = new List<double[]>();
                foreach (var frame in frames)
                    spectrogram.Add(analyzer.ProcessFramesFFT(frame));

                var peaks = analyzer.GetFrequencyPeaks(spectrogram);
                var fingerprints = hasher.GenerateFingerprints(peaks);

                Invoke(() => Log($"Searching database for {fingerprints.Count} snippet fingerprints..."));

                var result = matcher.FindBestMatch(fingerprints, db);

                Invoke(() =>
                {
                    string summary = $"Best Match: {result.SongName} | Score: {result.Score}";
                    Log(summary);
                    lblResult.Text = summary;
                });
            });

            SetButtonsEnabled(true);
        }
    }
}