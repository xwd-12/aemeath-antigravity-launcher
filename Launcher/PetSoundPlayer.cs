using System.IO;
using System.Media;
using System.Windows.Media;

namespace AemeathLauncher;

internal sealed class PetSoundPlayer : IDisposable
{
    private readonly string _voiceRoot;
    private readonly Random _rng = new();
    private readonly Dictionary<string, int> _lastClipIdx = new(StringComparer.OrdinalIgnoreCase);

    private readonly byte[] _pickupWav;
    private readonly byte[] _dropWav;
    private readonly byte[] _tapWav;
    private readonly byte[] _flipWav;

    private MediaPlayer? _mediaPlayer;
    private bool _disposed;

    public PetSoundPlayer(string rootDir)
    {
        _voiceRoot = Path.Combine(rootDir, "assets", "voice");

        // 预生成轻柔、无刺耳感的内置微音效（低音量暖音风铃/毛绒触感）
        _pickupWav = BuildSoftChimeWav(
            notesHz: [523.25, 698.46],
            noteDurationSec: 0.055,
            gapSec: 0.008,
            volume: 0.14);

        _dropWav = BuildSoftChimeWav(
            notesHz: [440.0, 329.63],
            noteDurationSec: 0.052,
            gapSec: 0.004,
            volume: 0.13);

        _tapWav = BuildSoftChimeWav(
            notesHz: [659.25],
            noteDurationSec: 0.068,
            gapSec: 0.0,
            volume: 0.11);

        _flipWav = BuildSoftChimeWav(
            notesHz: [587.33, 880.0],
            noteDurationSec: 0.050,
            gapSec: 0.010,
            volume: 0.12);
    }

    public void PlayPickup(bool enabled)
    {
        if (!enabled || _disposed) return;
        if (TryPlayCustomVoice("drag_start")) return;
        PlayWavAsync(_pickupWav);
    }

    public void PlayDrop(bool enabled)
    {
        if (!enabled || _disposed) return;
        if (TryPlayCustomVoice("drag_drop")) return;
        PlayWavAsync(_dropWav);
    }

    public void PlayTap(bool enabled)
    {
        if (!enabled || _disposed) return;
        if (TryPlayCustomVoice("click")) return;
        PlayWavAsync(_tapWav);
    }

    public void PlayFlip(bool enabled)
    {
        if (!enabled || _disposed) return;
        PlayWavAsync(_flipWav);
    }

    private bool TryPlayCustomVoice(string category)
    {
        try
        {
            string dir = Path.Combine(_voiceRoot, category);
            if (!Directory.Exists(dir)) return false;

            string[] files = Directory.EnumerateFiles(dir)
                .Where(f =>
                    f.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ||
                    f.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (files.Length == 0) return false;

            int idx = _rng.Next(files.Length);
            if (files.Length > 1 && _lastClipIdx.TryGetValue(category, out int prev) && prev == idx)
            {
                idx = (idx + 1 + _rng.Next(files.Length - 1)) % files.Length;
            }
            _lastClipIdx[category] = idx;

            _mediaPlayer ??= new MediaPlayer();
            _mediaPlayer.Stop();
            _mediaPlayer.Open(new Uri(files[idx], UriKind.Absolute));
            _mediaPlayer.Volume = 0.72;
            _mediaPlayer.Play();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void PlayWavAsync(byte[] wavBytes)
    {
        _ = Task.Run(() =>
        {
            try
            {
                using var ms = new MemoryStream(wavBytes, writable: false);
                using var sp = new SoundPlayer(ms);
                sp.PlaySync();
            }
            catch
            {
                // 忽略音频设备不可用异常
            }
        });
    }

    private static byte[] BuildSoftChimeWav(double[] notesHz, double noteDurationSec, double gapSec, double volume)
    {
        const int sampleRate = 22050;
        int noteSamples = (int)(sampleRate * noteDurationSec);
        int gapSamples = (int)(sampleRate * gapSec);
        int tailSamples = (int)(sampleRate * 0.045);
        int totalSamples = notesHz.Length * noteSamples + Math.Max(0, notesHz.Length - 1) * gapSamples + tailSamples;

        var pcm = new short[totalSamples];

        for (int n = 0; n < notesHz.Length; n++)
        {
            double freq = notesHz[n];
            int start = n * (noteSamples + gapSamples);
            int span = noteSamples + tailSamples;

            for (int i = 0; i < span && start + i < totalSamples; i++)
            {
                double t = i / (double)sampleRate;
                double attack = Math.Min(1.0, t / 0.008);
                double decay = Math.Exp(-t * 28.0);
                double env = attack * decay;

                // 基频 + 极轻泛音，柔和不刺耳
                double wave = Math.Sin(2.0 * Math.PI * freq * t) * 0.82
                            + Math.Sin(2.0 * Math.PI * freq * 2.0 * t) * 0.18;

                double mixed = pcm[start + i] / 32767.0 + wave * env * volume;
                pcm[start + i] = (short)Math.Clamp(mixed * 32767.0, -32767.0, 32767.0);
            }
        }

        using var ms = new MemoryStream(44 + pcm.Length * 2);
        using var bw = new BinaryWriter(ms);

        int dataBytes = pcm.Length * 2;
        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)1); // Mono
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(dataBytes);

        for (int i = 0; i < pcm.Length; i++)
        {
            bw.Write(pcm[i]);
        }

        return ms.ToArray();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _mediaPlayer?.Stop();
            _mediaPlayer?.Close();
        }
        catch
        {
            // ignore
        }
        _mediaPlayer = null;
    }
}
