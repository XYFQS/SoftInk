using System.Globalization;
using System.Speech.Synthesis;

namespace SoftInk.Services;

/// <summary>
/// 100% offline pronunciation powered by native Windows SAPI5 voices (zero network access).
/// </summary>
public sealed class OfflineSpeechService : IDisposable
{
    private readonly object _sync = new();
    private SpeechSynthesizer? _synth;
    private List<InstalledVoice>? _voices;
    private bool _disposed;

    /// <summary>
    /// Speaks a word or short phrase offline. Cancels any currently playing utterance immediately.
    /// AccentHint accepts "英" (en-GB), "美" (en-US), or null/auto.
    /// </summary>
    public void Speak(string? text, string? accentHint = null)
    {
        if (_disposed || string.IsNullOrWhiteSpace(text)) return;

        var trimmed = text.Trim();
        _ = Task.Run(() =>
        {
            lock (_sync)
            {
                if (_disposed) return;
                try
                {
                    EnsureInitialized();
                    if (_synth is null) return;

                    _synth.SpeakAsyncCancelAll();
                    SelectBestVoice(_synth, trimmed, accentHint);
                    _synth.Rate = 0;
                    _synth.Volume = 100;
                    _synth.SpeakAsync(trimmed);
                }
                catch
                {
                    // Gracefully ignore missing TTS voices or audio device issues
                }
            }
        });
    }

    private void EnsureInitialized()
    {
        if (_synth is not null) return;
        var synth = new SpeechSynthesizer();
        synth.SetOutputToDefaultAudioDevice();
        _voices = synth.GetInstalledVoices().Where(v => v.Enabled).ToList();
        _synth = synth;
    }

    private void SelectBestVoice(SpeechSynthesizer synth, string text, string? accentHint)
    {
        if (_voices is null || _voices.Count == 0) return;

        var isChinese = TextCleaner.ContainsChinese(text);
        string[] preferredCultures = isChinese
            ? ["zh-CN", "zh-TW", "zh-HK", "zh"]
            : accentHint switch
            {
                "英" => ["en-GB", "en-US", "en"],
                "美" => ["en-US", "en-GB", "en"],
                _ => ["en-US", "en-GB", "en"]
            };

        foreach (var pref in preferredCultures)
        {
            var match = _voices.FirstOrDefault(v =>
                v.VoiceInfo.Culture.Name.Equals(pref, StringComparison.OrdinalIgnoreCase) ||
                v.VoiceInfo.Culture.Name.StartsWith(pref + "-", StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                synth.SelectVoice(match.VoiceInfo.Name);
                return;
            }
        }

        try
        {
            synth.SelectVoiceByHints(VoiceGender.NotSet, VoiceAge.NotSet, 0,
                CultureInfo.GetCultureInfo(isChinese ? "zh-CN" : "en-US"));
        }
        catch
        {
            // Keep default Windows voice
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                _synth?.SpeakAsyncCancelAll();
                _synth?.Dispose();
            }
            catch
            {
            }
            finally
            {
                _synth = null;
            }
        }
    }
}
