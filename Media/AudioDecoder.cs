using System;
using System.Collections.Generic;
using System.Text;
using NAudio.Wave;

namespace AudioMatcher.Media
{
    internal class AudioDecoder
    {

        // Function to read audio files
        public AudioData ReadAudioFile(string file_path)
        {
            try
            {
                // Read file safely
                using var reader = new AudioFileReader(file_path);
                int sample_rate = reader.WaveFormat.SampleRate;
                int channels = reader.WaveFormat.Channels;


                // The AudioFileReader converts audio to 32-bit floats (each one is 4 bytes), meaning ->
                // the total number of samples from a snippet is the file's byte lenght divided by 4.
                int total_samples = (int)(reader.Length / 4);

                // The count of samples should be a multiplier of the channel count, so that there are
                // no errors for out of bounds data
                total_samples -= (total_samples % channels);

                // Array to hold all samples from the file
                float[] all_samples = new float[total_samples];

                // ISampleProvider turns audio files into appropriate data (into float numbers, not just raw bytes)
                // Floats range between -1.0 and 1.0
                ISampleProvider sampleProvider = reader;

                // Track exactly how many floats are read into buffer
                int samples_read = sampleProvider.Read(all_samples);

                float[] final_samples; // array holding final formatted MONO audio

                // If audio is in Stereo (which is 2 channels), it must go to Mono (which is 1 channel)
                if (channels == 2)
                {
                    final_samples = new float[total_samples / 2]; // half size array since it's going into 1 channel
                    int mono_index = 0;

                    // Looping through array while jumping 2 because audio is left - right pairs consequently
                    for (int i = 0; i < total_samples - 1; i += 2)
                    {
                        // Merge left and right signals into a single wave of audio
                        final_samples[mono_index] = (all_samples[i] + all_samples[i + 1]) / 2.0f;
                        mono_index++;
                    }
                }
                else
                {
                    // If file is already Mono, size of array is just the samples that are read
                    final_samples = new float[samples_read];
                    Array.Copy(all_samples, final_samples, samples_read);
                }
        
                return new AudioData(final_samples, sample_rate);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error reading audio file: {ex.Message}");
                return null;
            }
        }
    }
}
