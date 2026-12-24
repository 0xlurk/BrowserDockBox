using System;
using System.Collections.Generic;
using System.IO;
using System.Media;

namespace BrowserDockBox;

public record SoundTrackInfo(string Id, string DisplayName);

public static class SoundSynthesizer
{
    public static readonly SoundTrackInfo[] Tracks =
    {
        new("short_chime",   "短(2.5秒) 清脆風鈴"),
        new("short_harp",    "短(2.5秒) 水滴豎琴"),
        new("short_marimba", "短(2.4秒) 溫暖木琴"),
        new("long_musicbox", "長(10秒) 夢幻八音盒"),
        new("long_piano",    "長(10秒) 午後電鋼琴"),
        new("long_harp",     "長(10秒) 星空豎琴"),
    };

    private enum Timbre { MusicBox, Harp, WarmPiano, Marimba }

    private record NoteEvent(double StartSec, double DurationSec, int MidiNote, double Velocity, Timbre Tone, double Pan = 0.0);

    private const int SampleRate = 44100;
    private static SoundPlayer? _player;
    private static MemoryStream? _currentStream;
    private static readonly Dictionary<string, byte[]> _cache = new();

    public static void Play(string trackId, double volume)
    {
        Stop();
        try
        {
            volume = Math.Clamp(volume, 0.05, 1.0);
            string cacheKey = $"{trackId}_{Math.Round(volume, 2):0.00}";
            if (!_cache.TryGetValue(cacheKey, out byte[]? wavBytes))
            {
                wavBytes = BuildTrackWav(trackId, volume);
                _cache[cacheKey] = wavBytes;
            }

            _currentStream = new MemoryStream(wavBytes, writable: false);
            _player = new SoundPlayer(_currentStream);
            _player.Play();
        }
        catch
        {
            // Ignore audio device errors gracefully
        }
    }

    public static void Stop()
    {
        try
        {
            _player?.Stop();
            _player?.Dispose();
            _player = null;

            _currentStream?.Dispose();
            _currentStream = null;
        }
        catch { }
    }

    private static byte[] BuildTrackWav(string trackId, double masterVolume)
    {
        var (notes, totalSeconds) = trackId switch
        {
            "short_chime"   => ComposeShortChime(),
            "short_harp"    => ComposeShortHarp(),
            "short_marimba" => ComposeShortMarimba(),
            "long_musicbox" => ComposeLongMusicBox(),
            "long_piano"    => ComposeLongPiano(),
            "long_harp"     => ComposeLongHarp(),
            _               => ComposeShortChime()
        };

        int totalSamples = (int)(totalSeconds * SampleRate);
        var left = new double[totalSamples];
        var right = new double[totalSamples];

        foreach (var n in notes)
        {
            RenderNote(left, right, n);
        }

        // Gentle stereo echo / room shimmer so tones feel warm and musical (never harsh beeps)
        ApplySoftStereoEcho(left, right);

        // Normalize peak safely and apply master volume
        double peak = 0.001;
        for (int i = 0; i < totalSamples; i++)
        {
            double aL = Math.Abs(left[i]);
            double aR = Math.Abs(right[i]);
            if (aL > peak) peak = aL;
            if (aR > peak) peak = aR;
        }

        double gain = (0.78 / peak) * masterVolume;

        // Smooth fade-out on the last 120ms to guarantee zero end-click
        int fadeOutSamples = Math.Min(totalSamples, (int)(0.12 * SampleRate));
        for (int i = 0; i < fadeOutSamples; i++)
        {
            int idx = totalSamples - fadeOutSamples + i;
            double fade = 1.0 - (double)i / fadeOutSamples;
            left[idx] *= fade;
            right[idx] *= fade;
        }

        return EncodeStereoWav16(left, right, gain);
    }

    private static double MidiToFreq(int midi) => 440.0 * Math.Pow(2.0, (midi - 69) / 12.0);

    private static void RenderNote(double[] left, double[] right, NoteEvent n)
    {
        int startIdx = Math.Max(0, (int)(n.StartSec * SampleRate));
        int lenSamples = (int)(n.DurationSec * SampleRate);
        int endIdx = Math.Min(left.Length, startIdx + lenSamples);
        if (startIdx >= endIdx) return;

        double freq = MidiToFreq(n.MidiNote);
        double twoPiF = 2.0 * Math.PI * freq;

        // Equal-power stereo panning
        double panAngle = (Math.Clamp(n.Pan, -1.0, 1.0) + 1.0) * 0.25 * Math.PI;
        double panL = Math.Cos(panAngle);
        double panR = Math.Sin(panAngle);

        double attackSec = n.Tone switch
        {
            Timbre.MusicBox => 0.006,
            Timbre.Harp => 0.008,
            Timbre.WarmPiano => 0.014,
            Timbre.Marimba => 0.005,
            _ => 0.01
        };

        double decayRate = n.Tone switch
        {
            Timbre.MusicBox => 2.4,
            Timbre.Harp => 2.8,
            Timbre.WarmPiano => 2.1,
            Timbre.Marimba => 5.5,
            _ => 3.0
        };

        for (int i = startIdx; i < endIdx; i++)
        {
            double t = (i - startIdx) / (double)SampleRate;
            double rem = (endIdx - i) / (double)SampleRate;

            double env = t < attackSec
                ? (t / attackSec)
                : Math.Exp(-(t - attackSec) * decayRate);

            // Soft release tail at end of note window
            if (rem < 0.05)
            {
                env *= (rem / 0.05);
            }

            double sample = n.Tone switch
            {
                Timbre.MusicBox =>
                    Math.Sin(twoPiF * t) * 1.0 +
                    Math.Sin(twoPiF * 2.0 * t) * 0.24 * Math.Exp(-t * 3.8) +
                    Math.Sin(twoPiF * 3.0 * t) * 0.08 * Math.Exp(-t * 6.0),

                Timbre.Harp =>
                    Math.Sin(twoPiF * t) * 1.0 +
                    Math.Sin(twoPiF * 2.0 * t) * 0.34 * Math.Exp(-t * 4.2) +
                    Math.Sin(twoPiF * 3.0 * t) * 0.13 * Math.Exp(-t * 6.5) +
                    Math.Sin(twoPiF * 4.0 * t) * 0.04 * Math.Exp(-t * 8.5),

                Timbre.WarmPiano =>
                    (Math.Sin(twoPiF * t) + Math.Sin(twoPiF * 1.0012 * t)) * 0.52 +
                    Math.Sin(twoPiF * 2.0 * t) * 0.32 * Math.Exp(-t * 3.2) +
                    Math.Sin(twoPiF * 3.0 * t) * 0.11 * Math.Exp(-t * 5.2),

                Timbre.Marimba =>
                    Math.Sin(twoPiF * t) * 1.0 +
                    Math.Sin(twoPiF * 4.0 * t) * 0.20 * Math.Exp(-t * 14.0),

                _ => Math.Sin(twoPiF * t)
            };

            double val = sample * env * n.Velocity;
            left[i] += val * panL;
            right[i] += val * panR;
        }
    }

    private static void ApplySoftStereoEcho(double[] left, double[] right)
    {
        int d1 = (int)(0.175 * SampleRate);
        int d2 = (int)(0.245 * SampleRate);

        for (int i = 0; i < left.Length; i++)
        {
            if (i >= d1)
            {
                right[i] += left[i - d1] * 0.22;
            }
            if (i >= d2)
            {
                left[i] += right[i - d2] * 0.17;
            }
        }
    }

    private static byte[] EncodeStereoWav16(double[] left, double[] right, double gain)
    {
        int samples = left.Length;
        int dataBytes = samples * 2 * 2; // 2 channels * 16-bit
        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms);

        // RIFF header
        bw.Write(new[] { 'R', 'I', 'F', 'F' });
        bw.Write(36 + dataBytes);
        bw.Write(new[] { 'W', 'A', 'V', 'E' });

        // fmt chunk
        bw.Write(new[] { 'f', 'm', 't', ' ' });
        bw.Write(16);
        bw.Write((short)1);               // PCM
        bw.Write((short)2);               // Stereo
        bw.Write(SampleRate);
        bw.Write(SampleRate * 4);         // ByteRate
        bw.Write((short)4);               // BlockAlign
        bw.Write((short)16);              // BitsPerSample

        // data chunk
        bw.Write(new[] { 'd', 'a', 't', 'a' });
        bw.Write(dataBytes);

        for (int i = 0; i < samples; i++)
        {
            double l = Math.Tanh(left[i] * gain);
            double r = Math.Tanh(right[i] * gain);
            bw.Write((short)(l * 32760));
            bw.Write((short)(r * 32760));
        }

        return ms.ToArray();
    }

    // ==================== 3 Short Tracks (<= 3 sec) ====================

    // 1. 短(2.5秒) 清脆風鈴 - Cmaj9 gentle ascending wind chime
    private static (List<NoteEvent>, double) ComposeShortChime()
    {
        var list = new List<NoteEvent>
        {
            new(0.00, 1.8, 72, 0.72, Timbre.MusicBox, -0.35), // C5
            new(0.18, 1.8, 76, 0.76, Timbre.MusicBox, -0.15), // E5
            new(0.36, 1.8, 79, 0.80, Timbre.MusicBox,  0.10), // G5
            new(0.54, 1.8, 83, 0.82, Timbre.MusicBox,  0.28), // B5
            new(0.74, 1.7, 86, 0.78, Timbre.MusicBox, -0.10), // D6
            new(0.96, 1.5, 84, 0.88, Timbre.MusicBox,  0.00), // C6
            new(0.96, 1.5, 79, 0.45, Timbre.WarmPiano, 0.00), // G5 warm pad
        };
        return (list, 2.5);
    }

    // 2. 短(2.5秒) 水滴豎琴 - G major pentatonic harp ripple
    private static (List<NoteEvent>, double) ComposeShortHarp()
    {
        var list = new List<NoteEvent>
        {
            new(0.00, 1.6, 67, 0.65, Timbre.Harp, -0.40), // G4
            new(0.14, 1.6, 74, 0.72, Timbre.Harp, -0.20), // D5
            new(0.28, 1.6, 76, 0.75, Timbre.Harp,  0.00), // E5
            new(0.44, 1.6, 79, 0.82, Timbre.Harp,  0.20), // G5
            new(0.62, 1.7, 83, 0.85, Timbre.Harp,  0.35), // B5
            new(0.84, 1.6, 86, 0.88, Timbre.Harp,  0.00), // D6
            new(0.84, 1.6, 79, 0.45, Timbre.Harp, -0.25), // G5 harmony
        };
        return (list, 2.5);
    }

    // 3. 短(2.4秒) 溫暖木琴 - F major playful gentle marimba motif
    private static (List<NoteEvent>, double) ComposeShortMarimba()
    {
        var list = new List<NoteEvent>
        {
            new(0.00, 0.8, 65, 0.78, Timbre.Marimba, -0.30), // F4
            new(0.16, 0.8, 69, 0.82, Timbre.Marimba, -0.10), // A4
            new(0.32, 0.9, 72, 0.85, Timbre.Marimba,  0.15), // C5
            new(0.50, 0.9, 74, 0.80, Timbre.Marimba,  0.30), // D5
            new(0.70, 0.9, 72, 0.76, Timbre.Marimba,  0.05), // C5
            new(0.92, 1.4, 77, 0.92, Timbre.Marimba,  0.00), // F5
            new(0.92, 1.4, 69, 0.50, Timbre.WarmPiano, 0.00), // A4 warm support
        };
        return (list, 2.4);
    }

    // ==================== 3 Long Tracks (~10 sec) ====================

    // 4. 長(10秒) 夢幻八音盒 - Cozy 3/4 music box waltz
    private static (List<NoteEvent>, double) ComposeLongMusicBox()
    {
        var list = new List<NoteEvent>();
        double beat = 0.38; // Gentle waltz pulse

        // Phrase bars: (bassMidi, chordMid1, chordMid2, melody notes with beat offset)
        void AddBar(int barIdx, int bass, int c1, int c2, params (double off, int midi, double vel)[] mel)
        {
            double t0 = barIdx * 3 * beat;
            list.Add(new(t0, 1.4, bass, 0.42, Timbre.WarmPiano, -0.30));
            list.Add(new(t0 + beat, 0.9, c1, 0.30, Timbre.MusicBox, 0.25));
            list.Add(new(t0 + 2 * beat, 0.9, c2, 0.30, Timbre.MusicBox, 0.30));

            foreach (var (off, midi, vel) in mel)
            {
                list.Add(new(t0 + off * beat, 1.5, midi, vel, Timbre.MusicBox, -0.05));
            }
        }

        // 8 bars (~9.1s + tail = 10s)
        AddBar(0, 60, 64, 67, (0.0, 76, 0.80), (1.0, 79, 0.75), (2.0, 84, 0.85)); // C: E5 G5 C6
        AddBar(1, 59, 62, 67, (0.0, 83, 0.82), (1.5, 79, 0.72), (2.0, 74, 0.70)); // G/B: B5 G5 D5
        AddBar(2, 57, 60, 64, (0.0, 76, 0.80), (1.0, 81, 0.82), (2.0, 79, 0.76)); // Am: E5 A5 G5
        AddBar(3, 52, 59, 64, (0.0, 76, 0.78), (2.0, 74, 0.72));                 // Em: E5 D5
        AddBar(4, 53, 57, 60, (0.0, 72, 0.78), (1.0, 77, 0.84), (2.0, 76, 0.78)); // F: C5 F5 E5
        AddBar(5, 60, 64, 67, (0.0, 74, 0.76), (1.0, 72, 0.74), (2.0, 76, 0.80)); // C: D5 C5 E5
        AddBar(6, 55, 59, 62, (0.0, 74, 0.80), (1.0, 79, 0.82), (2.0, 83, 0.84)); // G: D5 G5 B5
        AddBar(7, 60, 64, 67, (0.0, 84, 0.90), (0.0, 76, 0.50));                  // C: C6 resolve

        return (list, 10.0);
    }

    // 5. 長(10秒) 午後電鋼琴 - Warm Canon-inspired electric piano progression
    private static (List<NoteEvent>, double) ComposeLongPiano()
    {
        var list = new List<NoteEvent>();
        double step = 0.27;

        // 8 chords: C - G - Am - Em - F - C - F - G -> resolve C
        int[][] chords =
        {
            new[] { 48, 55, 60, 64, 76 }, // C
            new[] { 55, 59, 62, 67, 74 }, // G
            new[] { 57, 60, 64, 69, 72 }, // Am
            new[] { 52, 59, 64, 67, 71 }, // Em
            new[] { 53, 57, 60, 65, 69 }, // F
            new[] { 48, 55, 60, 64, 67 }, // C
            new[] { 53, 57, 60, 65, 72 }, // F
            new[] { 55, 59, 62, 67, 74 }, // G
        };

        int[][] melody =
        {
            new[] { 76, 79, 76, 72 },
            new[] { 74, 79, 74, 71 },
            new[] { 72, 76, 72, 69 },
            new[] { 71, 76, 71, 67 },
            new[] { 69, 72, 77, 76 },
            new[] { 72, 76, 79, 76 },
            new[] { 77, 76, 74, 72 },
            new[] { 74, 79, 83, 79 },
        };

        for (int bar = 0; bar < chords.Length; bar++)
        {
            double barStart = bar * 4 * step;
            var ch = chords[bar];
            // Soft warm left-hand arpeggio
            list.Add(new(barStart, 1.8, ch[0], 0.45, Timbre.WarmPiano, -0.35));
            list.Add(new(barStart + step, 1.4, ch[1], 0.36, Timbre.WarmPiano, -0.20));
            list.Add(new(barStart + 2 * step, 1.4, ch[2], 0.36, Timbre.WarmPiano, -0.05));
            list.Add(new(barStart + 3 * step, 1.4, ch[3], 0.38, Timbre.WarmPiano,  0.10));

            // Right-hand gentle melody
            var mel = melody[bar];
            for (int k = 0; k < 4; k++)
            {
                list.Add(new(barStart + k * step, 1.2, mel[k], 0.72, Timbre.WarmPiano, 0.20));
            }
        }

        // Warm Cmaj9 final resolve chord around 8.64s
        double endT = chords.Length * 4 * step;
        list.Add(new(endT, 1.35, 48, 0.50, Timbre.WarmPiano, -0.30));
        list.Add(new(endT + 0.05, 1.30, 60, 0.55, Timbre.WarmPiano, -0.10));
        list.Add(new(endT + 0.10, 1.25, 64, 0.55, Timbre.WarmPiano,  0.10));
        list.Add(new(endT + 0.15, 1.20, 74, 0.65, Timbre.WarmPiano,  0.20));
        list.Add(new(endT + 0.20, 1.15, 84, 0.80, Timbre.MusicBox,   0.00));

        return (list, 10.0);
    }

    // 6. 長(10秒) 星空豎琴 - Dreamy flowing harp arpeggios
    private static (List<NoteEvent>, double) ComposeLongHarp()
    {
        var list = new List<NoteEvent>();
        double step = 0.21;

        int[][] arps =
        {
            // Cmaj7
            new[] { 60, 64, 67, 71, 72, 76, 79, 83, 79, 76 },
            // Am9
            new[] { 57, 64, 67, 71, 72, 76, 79, 81, 76, 72 },
            // Fmaj7
            new[] { 53, 60, 64, 69, 72, 76, 77, 81, 76, 72 },
            // G6 -> resolve
            new[] { 55, 62, 64, 67, 71, 74, 79, 83, 86, 84 },
        };

        double t = 0.0;
        for (int p = 0; p < arps.Length; p++)
        {
            var seq = arps[p];
            // Soft pad root at start of each arpeggio
            list.Add(new(t, 2.2, seq[0] - 12, 0.38, Timbre.WarmPiano, 0.0));

            for (int i = 0; i < seq.Length; i++)
            {
                double pan = -0.45 + (i / (double)(seq.Length - 1)) * 0.90;
                double vel = 0.62 + (i == seq.Length - 2 ? 0.20 : 0.08);
                list.Add(new(t, 1.7, seq[i], vel, Timbre.Harp, pan));
                t += step;
            }
        }

        // Sparkling ending bell harmonics
        list.Add(new(t, 1.5, 72, 0.50, Timbre.Harp, -0.25));
        list.Add(new(t + 0.08, 1.5, 79, 0.55, Timbre.Harp, 0.25));
        list.Add(new(t + 0.16, 1.4, 84, 0.78, Timbre.MusicBox, 0.0));

        return (list, 10.0);
    }
}
