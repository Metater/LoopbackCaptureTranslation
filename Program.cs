// See https://aka.ms/new-console-template for more information
using System.Collections.Concurrent;
using NAudio.Wave;
using Vosk;

Console.WriteLine("Hello, World!");
Console.WriteLine("System Audio to Vosk Speech Recognition");

// Audio buffering constants
const int SAMPLE_RATE = 16000;
const int BUFFER_MS = 300;
const int BUFFER_SIZE_SAMPLES = SAMPLE_RATE * BUFFER_MS / 1000; // 4800 samples for 300ms at 16kHz

// Initialize Vosk
Vosk.Vosk.SetLogLevel(-1);
Model model = new Model(@"C:\Users\Connor\Documents\Projects\LoopbackCaptureTranslation\Models\vosk-model-small-en-us-0.15\"); // Path to your Vosk model folder

// Create recognizer with 16kHz sample rate (Vosk requirement)
VoskRecognizer recognizer = new VoskRecognizer(model, SAMPLE_RATE);
recognizer.SetMaxAlternatives(0);
recognizer.SetWords(true);

// Thread-safe queue for audio data - changed to short[]
ConcurrentQueue<short[]> audioQueue = new ConcurrentQueue<short[]>();
bool running = true;

// Audio buffering
List<short> audioBuffer = new List<short>(BUFFER_SIZE_SAMPLES);
object bufferLock = new object();

// Start the recognition task
Task recognitionTask = Task.Run(() =>
{
    while (running || !audioQueue.IsEmpty)
    {
        if (audioQueue.TryDequeue(out short[] buffer))
        {
            if (recognizer.AcceptWaveform(buffer, buffer.Length))
            {
                Console.WriteLine($"Result: {recognizer.Result()}");
            }
            else
            {
                //Console.WriteLine($"Partial: {recognizer.PartialResult()}");
            }
        }
        else
        {
            Thread.Sleep(50);
        }
    }
    Console.WriteLine($"Final: {recognizer.FinalResult()}");
});

// Setup WasapiLoopbackCapture for system audio
using WasapiLoopbackCapture capture = new WasapiLoopbackCapture();

// Create a resampler to convert from system format to 16kHz mono PCM (Vosk requirement)
WaveFormat targetFormat = new WaveFormat(SAMPLE_RATE, 16, 1);
BufferedWaveProvider bufferedProvider = new BufferedWaveProvider(capture.WaveFormat)
{
    DiscardOnBufferOverflow = true
};
using MediaFoundationResampler resampler = new MediaFoundationResampler(bufferedProvider, targetFormat);

capture.DataAvailable += (sender, e) =>
{
    if (e.BytesRecorded > 0)
    {
        // Add captured audio to buffer
        bufferedProvider.AddSamples(e.Buffer, 0, e.BytesRecorded);

        // Read resampled data
        byte[] resampledBuffer = new byte[e.BytesRecorded];
        int bytesRead = resampler.Read(resampledBuffer, 0, resampledBuffer.Length);

        if (bytesRead > 0)
        {
            // Convert byte[] to short[] (16-bit PCM)
            short[] shortBuffer = new short[bytesRead / 2];
            Buffer.BlockCopy(resampledBuffer, 0, shortBuffer, 0, bytesRead);

            // Buffer audio in 300ms chunks
            lock (bufferLock)
            {
                audioBuffer.AddRange(shortBuffer);

                // Send to recognizer when we have enough samples
                while (audioBuffer.Count >= BUFFER_SIZE_SAMPLES)
                {
                    short[] chunk = audioBuffer.GetRange(0, BUFFER_SIZE_SAMPLES).ToArray();
                    audioBuffer.RemoveRange(0, BUFFER_SIZE_SAMPLES);
                    audioQueue.Enqueue(chunk);
                }
            }
        }
    }
};

capture.RecordingStopped += (sender, e) =>
{
    Console.WriteLine("Recording stopped.");

    // Flush remaining audio buffer
    lock (bufferLock)
    {
        if (audioBuffer.Count > 0)
        {
            audioQueue.Enqueue(audioBuffer.ToArray());
            audioBuffer.Clear();
        }
    }

    running = false;
};

Console.WriteLine($"Capturing system audio at {capture.WaveFormat.SampleRate}Hz, {capture.WaveFormat.Channels} channels");
Console.WriteLine($"Buffering audio in {BUFFER_MS}ms chunks ({BUFFER_SIZE_SAMPLES} samples)");
Console.WriteLine("Press any key to stop...");

capture.StartRecording();
Console.ReadKey();
capture.StopRecording();

// Wait for recognition to complete
await recognitionTask;

Console.WriteLine("Done.");