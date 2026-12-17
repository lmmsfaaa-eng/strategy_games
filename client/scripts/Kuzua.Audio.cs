using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private enum Cue { None, Build, Delivery, Raid, Blocked, Done, Battle }
    private const string AudioSettingsPath = "user://audio.cfg";
    private const int ScoreRate = 22050;
    private Sfx _effects = null!;
    private AudioStreamPlayer _music = null!;
    private PanelContainer _eventCard = null!;
    private Label _eventText = null!;
    private float _musicLevel = .5f, _effectsLevel = .8f;
    private double _eventSeconds;
    private readonly Dictionary<long, ulong> _lastBattleCue = new();

    private void SetupAudio()
    {
        var config = new ConfigFile();
        if (config.Load(AudioSettingsPath) == Error.Ok)
        {
            _musicLevel = ReadLevel("music", _musicLevel);
            _effectsLevel = ReadLevel("effects", _effectsLevel);
        }
        _effects = new Sfx();
        AddChild(_effects);
        _music = new AudioStreamPlayer();
        AddChild(_music);

        _eventText = Ui.Wrap("", 290, 15);
        _eventCard = Ui.Card(_eventText, 12);
        _eventCard.SetAnchorsAndOffsetsPreset(LayoutPreset.TopRight);
        _eventCard.OffsetLeft = -330;
        _eventCard.OffsetRight = -18;
        _eventCard.OffsetTop = 112;
        _eventCard.MouseFilter = MouseFilterEnum.Pass;
        _eventText.MouseFilter=MouseFilterEnum.Ignore;
        _eventCard.GuiInput+=ev=>{
            if(ev is InputEventMouseButton {Pressed:true,ButtonIndex:MouseButton.Left} && (_eventText.Text.StartsWith("Караван отправлен ·",StringComparison.Ordinal) ||
                _eventText.Text.Contains("отправляет вам",StringComparison.Ordinal)))
                TradeWindow();
        };
        _eventText.MouseFilter = MouseFilterEnum.Ignore;
        _eventCard.Hide();
        AddChild(_eventCard);

        if (DisplayServer.GetName() != "headless")
            CallDeferred(nameof(StartScore));
        ApplyAudioLevels();

        float ReadLevel(string key, float fallback)
        {
            float level = (float)config.GetValue("volume", key, fallback);
            return float.IsFinite(level) ? Mathf.Clamp(level, 0, 1) : fallback;
        }
    }

    private void StartScore()
    {
        _music.Stream = CreateScore();
        if (_musicLevel > 0) _music.Play();
    }

    private void ApplyAudioLevels()
    {
        _effects.Gain = _effectsLevel;
        _music.VolumeDb = -10 + Mathf.LinearToDb(Math.Max(.0001f, _musicLevel));
        _music.StreamPaused = _musicLevel == 0;
        if (_musicLevel > 0 && _music.Stream != null && !_music.Playing) _music.Play();
    }

    private Control AudioSlider(string title, bool music)
    {
        var slider = new HSlider
        {
            MaxValue = 100,
            Step = 1,
            Value = Mathf.Round(100 * (music ? _musicLevel : _effectsLevel)),
            CustomMinimumSize = new Vector2(135, 24),
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        var amount = Ui.Lbl($"{slider.Value:0}%", 14);
        amount.CustomMinimumSize = new Vector2(44, 0);
        slider.ValueChanged += value =>
        {
            if (music) _musicLevel = (float)value / 100;
            else _effectsLevel = (float)value / 100;
            ApplyAudioLevels();
            amount.Text = $"{value:0}%";
            var config = new ConfigFile();
            config.SetValue("volume", "music", _musicLevel);
            config.SetValue("volume", "effects", _effectsLevel);
            if (config.Save(AudioSettingsPath) != Error.Ok)
                GD.PushWarning("Could not save Kuzua audio settings.");
        };
        if (!music) slider.DragEnded += changed => { if (changed) PlayCue(Cue.Delivery); };
        var label = Ui.Lbl(title, 14);
        label.CustomMinimumSize = new Vector2(94, 0);
        return Ui.H(10, label, slider, amount);
    }

    private void PresentNotice(string message, Cue cue)
    {
        if (message.Length > 0)
        {
            RecordEvent(message);
            _eventText.Text = message;
            _eventSeconds = 5;
        }
        PlayCue(cue);
    }

    private void UpdateNotices(double delta)
    {
        _eventSeconds = Math.Max(0, _eventSeconds - delta);
        _eventCard.Visible = _eventSeconds > 0 && _frontMenu?.Visible != true;
    }

    private void PlayCue(Cue cue)
    {
        if (DisplayServer.GetName() == "headless") return;
        switch (cue)
        {
            case Cue.Build: _effects.Play(Sfx.Id.Build); break;
            case Cue.Delivery: _effects.Play(Sfx.Id.Delivery); break;
            case Cue.Raid: _effects.Play(Sfx.Id.Raid); break;
            case Cue.Blocked: _effects.Play(Sfx.Id.Error); break;
            case Cue.Done: _effects.Play(Sfx.Id.Turn); break;
            case Cue.Battle: _effects.Play(Sfx.Id.Combat); break;
        }
    }

    private void BattleCue(long owner)
    {
        ulong now = Time.GetTicksMsec();
        if (_lastBattleCue.TryGetValue(owner, out ulong last) && now - last < 850) return;
        _lastBattleCue[owner] = now;
        NotifyShipment(owner, "", Cue.Battle);
    }

    // Original 16-bar score. Notes wrap through the loop boundary so decays remain continuous.
    private static AudioStreamWav CreateScore()
    {
        const double beat = .8;
        int[] roots = { 50, 46, 53, 48, 50, 46, 55, 48, 53, 48, 50, 46, 55, 50, 46, 48 };
        int[] melody = { 69, 65, 67, 64, 69, 72, 70, 67, 72, 67, 65, 62, 67, 69, 65, 64 };
        var samples = new float[(int)(roots.Length * 4 * beat * ScoreRate)];
        for (int bar = 0; bar < roots.Length; bar++)
        {
            int root = roots[bar];
            double start = bar * 4;
            Note(root - 12, start, 4.35, .16, false);
            Note(root + 7, start + .75, 3.75, .10, false);
            Note(root + (root is 50 or 55 ? 3 : 4) + 12, start + 1.5, 3.25, .06, false);
            Note(root + 12, start + .25, 1.55, .21, true);
            Note(root + 19, start + 1.25, 1.45, .17, true);
            Note(melody[bar], start + 2.25, 2.5, .25, true);
            if (bar % 2 == 0) Note(melody[bar] - 2, start + 3.5, 1.6, .12, true);
        }

        var pcm = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            short value = (short)(Math.Clamp(samples[i], -1, 1) * short.MaxValue);
            pcm[2 * i] = (byte)value;
            pcm[2 * i + 1] = (byte)(value >> 8);
        }
        return new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = ScoreRate, Data = pcm,
            LoopMode = AudioStreamWav.LoopModeEnum.Forward, LoopBegin = 0, LoopEnd = samples.Length
        };

        void Note(int midi, double start, double duration, double level, bool pluck)
        {
            int offset = (int)(start * beat * ScoreRate);
            int frames = (int)(duration * beat * ScoreRate);
            double phaseStep = Math.Tau * 440 * Math.Pow(2, (midi - 69) / 12.0) / ScoreRate;
            for (int i = 0; i < frames; i++)
            {
                double t = i / (double)ScoreRate;
                double envelope = Math.Min(1, t / (pluck ? .018 : .42))
                    * Math.Min(1, (frames - i) / (ScoreRate * (pluck ? .26 : .85)));
                if (pluck) envelope *= Math.Exp(-2.1 * t);
                double phase = i * phaseStep;
                double wave = Math.Sin(phase) + .23 * Math.Sin(phase * 2);
                if (pluck) wave += .10 * Math.Sin(phase * 3.01);
                samples[(offset + i) % samples.Length] += (float)(wave * envelope * level);
            }
        }
    }

    private void VerifyAudio()
    {
        if (_music.Stream == null) StartScore();
        var track = _music.Stream as AudioStreamWav
            ?? throw new InvalidOperationException("The Kuzua score is missing.");
        byte[] pcm = track.Data;
        int Peak(int firstSample) => Enumerable.Range(firstSample, ScoreRate)
            .Max(i => Math.Abs((int)BitConverter.ToInt16(pcm, i * 2)));
        bool score = track.LoopMode == AudioStreamWav.LoopModeEnum.Forward &&
            track.LoopEnd == pcm.Length / 2 && track.GetLength() > 50 &&
            Peak(0) is > 500 and < short.MaxValue && Peak(track.LoopEnd - ScoreRate) is > 500 and < short.MaxValue;
        var effects = AudioSlider("Эффекты", false);
        var slider = effects.GetChildren().OfType<HSlider>().Single();
        bool sliderReady = slider.Value == Mathf.Round(_effectsLevel * 100);
        PresentNotice("Караван доставил груз", Cue.Delivery);
        UpdateNotices(.1);
        bool card = _eventCard.Visible && _eventText.Text == "Караван доставил груз";
        _musicLevel = 0;
        ApplyAudioLevels();
        bool paused = _music.StreamPaused;
        _musicLevel = .5f;
        ApplyAudioLevels();
        bool resumed = _music.Playing && !_music.StreamPaused;
        UpdateNotices(6);
        bool expired = !_eventCard.Visible;
        GD.Print($"Audio: score={score}, slider={sliderReady}, notice={card}, mute={paused}, resumes={resumed}, expires={expired}");
        effects.Free();
        QuitWithAudio(score && sliderReady && card && paused && resumed && expired ? 0 : 1);
    }

    private void QuitWithAudio(int exitCode = 0)
    {
        _music.Stop();
        _music.Stream = null;
        _effects.StopAll();
        GetTree().CreateTimer(.25).Timeout += () => GetTree().Quit(exitCode);
    }
}
