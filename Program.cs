using System;
using System.Diagnostics;
using AudioMatcher.Hashing;
using AudioMatcher.Media;
using AudioMatcher.Transform;
using AudioMatcher.Database;
using AudioMatcher.Matching;

namespace AudioMatcher
{
    internal class Program
    {

        // Instances of components to be accessed easily later
        static FingerprintDatabase db;
        static AudioDecoder decoder;
        static AudioAnalyzer analyzer;
        static CombinatorialHasher hasher;
        static TrackMatcher matcher;
        static MicrophoneRecorder mic;

        static void Main(string[] args)
        {
            // Initialize all layers
            db = new FingerprintDatabase();
            decoder = new AudioDecoder();
            analyzer = new AudioAnalyzer();
            hasher = new CombinatorialHasher();
            matcher = new TrackMatcher();
            mic = new MicrophoneRecorder();

            bool is_running = true; // tracks whether we've exited

            Console.WriteLine("-AudioMatcher-\n");

            // Handles commands in the application
            while (is_running)
            {
                Console.WriteLine("Select option:");
                Console.WriteLine("1. Ingest file to database");
                Console.WriteLine("2. Live Matching (Uses system microphone)");
                Console.WriteLine("3. Exit");
                Console.WriteLine("4. Test Match (Insert Snippet)\n");

                string choice = Console.ReadLine();

                switch (choice)
                {
                    case "1":
                        RunIngestion();
                        break;
                    case "2":
                        RunLiveMatch();
                        break;
                    case "3":
                        is_running = false;
                        Console.WriteLine("Shutting down...");
                        break;
                    case "4":
                        RunSnippetTest();
                        break;
                    default:
                        Console.WriteLine("Invalid selection. Try again\n");
                        break;
                }
            }
        }

        // Track Ingestion pipleine - file -> comb. hashes that are saved in SQLite
        static void RunIngestion()
        {
            Console.WriteLine("Enter path to file:\t");
            string file_path = Console.ReadLine().Trim('"'); // Trimmed so that paths can be pasted using "Copy as Path" option on Windows

            if (!File.Exists(file_path))
            {
                Console.WriteLine("Error! File not found.");
                return;
            }

            Console.WriteLine($"Reading data from {Path.GetFileName(file_path)}.");

            // Decode audio file into floating-point PCM samples
            AudioData audio = decoder.ReadAudioFile(file_path);
            if (audio == null) return;

            // Split audio into 4096-sample chunks (called frames)
            List<float[]> frames = analyzer.CreateFrames(audio.Samples);

            // Transform the data into data about the audio's frequencies using FFT
            List<double[]> spectrogram = new List<double[]>();
            foreach (float[] frame in frames)
            {
                double[] fft_result = analyzer.ProcessFramesFFT(frame);
                spectrogram.Add(fft_result);
            }

            // Find loudest freq. peaks (the data we need for matching)
            List<Peak> peaks = analyzer.GetFrequencyPeaks(spectrogram);

            // Make paris of peaks based on the time between them to create hashes
            List<Fingerprint> fingerprints = hasher.GenerateFingerprints(peaks);

            // Song name is just saved as the name of the file (withouth the extension (e.g. .wav))
            string song_name = Path.GetFileNameWithoutExtension(file_path);

            Console.WriteLine($"Saving {fingerprints.Count} fingerprints to SQLite...");

            // Finally save whats generated to db
            db.AddTrack(song_name, fingerprints);

            Console.WriteLine("Track successfully ingested! \n");
        }

        // Live matching pipeline - audio recorded from microphone -> getting necessary data and comparing to find match
        static void RunLiveMatch()
        {
            Console.WriteLine("Press 'SPACEBAR' to open microphone for 4 seconds, or 'ESC' to cancel");

            var key_info = Console.ReadKey(true);
            if (key_info.Key == ConsoleKey.Escape)
            {
                Console.WriteLine("Live match cancelled.\n");
                return;
            }

            if (key_info.Key == ConsoleKey.Spacebar)
            {
                int record_seconds = 8;
                int sample_rate = 44100; // default sample rate (in hertz)

                // VVV Same process runs to create hashes from recorded audio VVV
                float[] live_audio = mic.Record(record_seconds, sample_rate);

                Console.WriteLine("Analyzing audio from live recording...");

                List<float[]> frames = analyzer.CreateFrames(live_audio);

                List<double[]> spectrogram = new List<double[]>();
                foreach (float[] frame in frames)
                {
                    double[] fft_result = analyzer.ProcessFramesFFT(frame);
                    spectrogram.Add(fft_result);
                }

                List<Peak> peaks = analyzer.GetFrequencyPeaks(spectrogram);

                List<Fingerprint> live_fingerprints = hasher.GenerateFingerprints(peaks);

                Console.WriteLine($"Searching database for {live_fingerprints.Count} live fingerprints...");

                // Search db and calculate the alignment of times to find the best possible match (if any)
                matcher.FindBestMatch(live_fingerprints, db);
                Console.WriteLine();
            }
        }
        static void RunSnippetTest()
        {
            Console.WriteLine("Enter path to file to extract the snippet from it:\t");
            string file_path = Console.ReadLine().Trim('"');

            if (!File.Exists(file_path))
            {
                Console.WriteLine("Error! File not found.");
                return;
            }

            AudioData audio = decoder.ReadAudioFile(file_path);
            if (audio == null)
            {
                return;
            }

            // Simulate an 8 sec long recording that starts at sec 30 of the song
            int start_second = 50;
            int duration_seconds = 8;
            
            // Get the exact indices of the array
            int start_index = audio.SampleRate * start_second;
            int length = audio.SampleRate * duration_seconds;
            
            if (start_index + length > audio.Samples.Length)
            {
                Console.WriteLine("File is too short to extract this snippet.");
                return;
            }

            // Cut the array
            float[] snippet_audio = new float[length];
            Array.Copy(audio.Samples, start_index, snippet_audio, 0, length);

            // Run DSP pipeline
            List<float[]> frames = analyzer.CreateFrames(snippet_audio);

            List<double[]> spectrogram = new List<double[]>();
            foreach (float[] frame in frames)
            {
                double[] fft_results = analyzer.ProcessFramesFFT(frame);
                spectrogram.Add(fft_results);
            }

            List<Peak> peaks = analyzer.GetFrequencyPeaks(spectrogram);
            List<Fingerprint> snippet_fingerprints = hasher.GenerateFingerprints(peaks);

            Console.WriteLine($"Searching database for {snippet_fingerprints.Count} snippet fingerprints...");

            matcher.FindBestMatch(snippet_fingerprints, db);
            Console.WriteLine();
        }
    }
}
