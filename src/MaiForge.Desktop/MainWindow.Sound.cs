// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Cue = MaiForge.Simai.Cue;
using NAudio.Wave;
using static MaiForge.Core.Messages;

namespace MaiForge.Desktop;

public sealed partial class MainWindow
{
    private static string MixPath => Path.Combine(LocalMedia.Root, "mix.json");

    private void ApplyMix(SoundMix mix)
    {
        _mix = mix;
        Volume.Value = Math.Round(mix.Music * 100d);
        _transport.SetVolume(PlaybackMix);
    }

    private void LoadSoundSettings()
    {
        if (File.Exists(MixPath) && JsonSerializer.Deserialize<SoundMix>(File.ReadAllText(MixPath)) is { } settings)
            ApplyMix(settings.Normalize());
    }

    private void SaveSoundSettings()
    {
        Directory.CreateDirectory(LocalMedia.Root);
        var tmp = MixPath + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(_mix));
            File.Move(tmp, MixPath, true);
        }
        finally { File.Delete(tmp); }
    }

    private async Task VolumeSettings()
    {
        var original = _mix;
        string[] names = [Tr("正解音"), Tr("按键与星头"), Tr("绝赞"), Tr("保护套"), Tr("触摸"), Tr("烟花"),
            Tr("星星滑动"), Tr("绝赞星星起点"), Tr("绝赞星星终点"), Tr("绝赞附加音"), Tr("触摸长按")];
        var main = new StackPanel { Spacing = 10 };
        var detail = new StackPanel { Spacing = 4 };
        WaveOutEvent? player = null;
        void StopSample()
        {
            player?.Stop();
            player?.Dispose();
            player = null;
        }
        void PlaySample(Cue cue)
        {
            StopSample();
            var data = LocalMedia.Sample(cue);
            if (data.Length == 0) throw new IOException(Tr("音效文件不可用"));
            var bytes = new byte[Math.Min(data.Length, AudioTrack.Rate * 2 * 3) * 2];
            Buffer.BlockCopy(data, 0, bytes, 0, bytes.Length);
            var buffer = new BufferedWaveProvider(new WaveFormat(AudioTrack.Rate, 16, 2)) { ReadFully = false };
            float gain = _mix.Gain(cue);
            var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(bytes.AsSpan());
            for (int i = 0; i < samples.Length; i++) samples[i] = (short)(gain * samples[i]);
            buffer.AddSamples(bytes, 0, bytes.Length);
            player = new WaveOutEvent();
            player.Init(buffer);
            player.Play();
        }
        var sliders = new List<(VolumeBar Bar, Func<SoundMix, float> Read)>();
        void Row(StackPanel host, string title, Func<SoundMix, float> read, Func<SoundMix, float, SoundMix> write, Cue? cue = null)
        {
            var bar = new VolumeBar { Height = 28, Minimum = 0, Maximum = 100, Value = Math.Round(read(_mix) * 100) };
            Avalonia.Automation.AutomationProperties.SetName(bar, title);
            sliders.Add((bar, read));
            var percent = Label($"{bar.Value:0}%", 12);
            percent.HorizontalAlignment = HorizontalAlignment.Right;
            var label = Label(title, 13, "#E6EBF2");
            var right = Pair(bar, percent, "*,40");
            if (cue is { } sample)
            {
                var play = Btn("▷", () => PlaySample(sample));
                play.Classes.Add("flat");
                ToolTip.SetTip(play, Tr("试听") + title);
                Avalonia.Automation.AutomationProperties.SetName(play, Tr("试听") + title);
                right = Pair(right, play, "*,30");
            }
            bar.PropertyChanged += (_, e) =>
            {
                if (e.Property != RangeBase.ValueProperty) return;
                percent.Text = $"{bar.Value:0}%";
                ApplyMix(write(_mix, (float)bar.Value / 100));
            };
            host.Children.Add(Pair(label, right, host == main ? "76,*" : "100,*"));
        }
        main.Children.Add(Label(Tr("混音"), 14, "#75E1CA"));
        Row(main, Tr("总音量"), m => m.Master, (m, v) => m with { Master = v });
        Row(main, Tr("音乐"), m => m.Music, (m, v) => m with { Music = v });
        Row(main, Tr("音符音"), m => m.Notes, (m, v) => m with { Notes = v });
        Row(main, Tr("正解音"), m => m.Answer, (m, v) => m with { Answer = v }, Cue.Answer);
        main.Children.Add(Label(Tr("拖动实时生效，取消恢复。试听会播放最多 3 秒。"), 12));
        main.Children.Add(Btn(Tr("恢复默认音量"), () =>
        {
            var reset = SoundMix.Default;
            foreach (var (bar, read) in sliders) bar.Value = Math.Round(read(reset) * 100);
            ApplyMix(reset);
        }));
        main.Margin = new Thickness(0, 0, 20, 0);
        detail.Children.Add(Label(Tr("音符音细分"), 14, "#75E1CA"));
        foreach (var kind in Enum.GetValues<Cue>().Skip(1))
        {
            int index = (int)kind;
            Row(detail, names[index], m => m.Detail[index], (m, value) =>
            {
                var levels = m.Detail.ToArray();
                levels[index] = value;
                return m with { Detail = levels };
            }, kind);
        }
        try
        {
            if (await Sheet(Tr("音量设置"), Pair(main, detail, "*,1.15*"), [Tr("应用"), Tr("取消")], 772) == 1)
                SaveSoundSettings();
            else ApplyMix(original);
        }
        finally { StopSample(); }
    }
}
