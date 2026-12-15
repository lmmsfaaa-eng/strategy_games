using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private const int JournalCapacity = 100;
    private const int MessageLimit = 240;
    private const ulong MessageIntervalMs = 450;
    private sealed record Message(long Sender, long Recipient, string Text, string? SenderName = null, string? RecipientName = null);
    private readonly Queue<Message> _messages = new();
    private readonly Queue<string> _events = new();
    private readonly Dictionary<long, ulong> _lastMessage = new();
    private PanelContainer _journal = null!;
    private TabBar _journalTabs = null!;
    private RichTextLabel _journalLog = null!;
    private Control _editorRow = null!;
    private OptionButton _messageTo = null!;
    private LineEdit _messageField = null!;
    private Button _journalToggle = null!;
    private int _unread;
    private (long Seat, string Name)[] _journalRecipients = Array.Empty<(long, string)>();

    private void SetupJournal(HBoxContainer hud)
    {
        _journalToggle = Ui.Btn("Журнал", () =>
        {
            if (_journal.Visible) CloseJournal();
            else OpenJournal();
        }, "Переговоры и события партии");
        _journalToggle.FocusMode = FocusModeEnum.None;
        hud.AddChild(_journalToggle);

        _journalTabs = new TabBar { SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(225, 0) };
        _journalTabs.AddTab("Переговоры");
        _journalTabs.AddTab("События");
        _journalTabs.TabChanged += _ => RefreshJournal();
        _journalLog = new RichTextLabel
        {
            ScrollFollowing = true, CustomMinimumSize = new Vector2(360, 205),
            SizeFlagsVertical = SizeFlags.ExpandFill, BbcodeEnabled = false,
            MouseFilter = MouseFilterEnum.Stop
        };
        _journalLog.AddThemeConstantOverride("line_separation", 5);
        _messageTo = new OptionButton { TooltipText = "Получатель сообщения" };
        _messageField = new LineEdit { PlaceholderText = "Сообщение…", MaxLength = MessageLimit, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        Action send = () =>
        {
            if (string.IsNullOrWhiteSpace(_messageField.Text)) return;
            SendMessage(_messageTo.GetSelectedId(), _messageField.Text);
            _messageField.Clear();
            _messageField.GrabFocus();
        };
        _messageField.TextSubmitted += _ => send();
        _editorRow = Ui.H(6, _messageTo, _messageField, Ui.Btn("Отправить", send));
        var close = Ui.Btn("Скрыть", CloseJournal, variation: "Flat");
        _journal = Ui.Card(Ui.V(8, Ui.H(3, _journalTabs, close), _journalLog, _editorRow), 12,
            new Color("#202d2b"), new Color("#526559"));
        _journal.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomRight);
        _journal.GrowHorizontal = GrowDirection.Begin;
        _journal.GrowVertical = GrowDirection.Begin;
        _journal.OffsetLeft = -436;
        _journal.OffsetRight = -18;
        _journal.OffsetTop = -324;
        _journal.OffsetBottom = -18;
        _journal.Hide();
        AddChild(_journal);
    }

    private void OpenJournal(bool compose = false)
    {
        if (!_hud.Visible) return;
        _journal.Show();
        if (compose && _peer != null) _journalTabs.CurrentTab = 0;
        else if (_peer == null) _journalTabs.CurrentTab = 1;
        RefreshJournal();
        if (compose && _editorRow.Visible) _messageField.GrabFocus();
    }

    private void CloseJournal()
    {
        _messageField.ReleaseFocus();
        _journal.Hide();
    }

    private bool JournalInput(InputEvent input)
    {
        if (!_hud.Visible || input is not InputEventKey { Pressed: true, Echo: false } key) return false;
        if (key.Keycode == Key.Escape && _journal.Visible)
        {
            CloseJournal();
            return true;
        }
        if (key.Keycode != Key.Enter || GetViewport().GuiGetFocusOwner() is LineEdit || _peer == null || _lobbyWaiting)
            return false;
        OpenJournal(compose: true);
        return true;
    }

    private void UpdateJournal()
    {
        if (!_hud.Visible && _journal.Visible) CloseJournal();
    }

    private void RefreshRecipients()
    {
        var recipients = _partyNames.Select((name, i) => (Seat: i + 1L, Name: name))
            .Where(item => !string.IsNullOrEmpty(item.Name) && item.Seat != LocalOwner).ToArray();
        if (_messageTo.ItemCount > 0 && recipients.SequenceEqual(_journalRecipients)) return;
        int previous = _messageTo.ItemCount == 0 ? 0 : _messageTo.GetSelectedId();
        _journalRecipients = recipients;
        _messageTo.Clear();
        _messageTo.AddItem("Всем", 0);
        foreach (var recipient in recipients) _messageTo.AddItem(recipient.Name, (int)recipient.Seat);
        _messageTo.Select(Math.Max(0, _messageTo.GetItemIndex(previous)));
    }

    private static void AppendBounded<T>(Queue<T> journal, T entry)
    {
        journal.Enqueue(entry);
        if (journal.Count > JournalCapacity) journal.Dequeue();
    }

    private void RecordEvent(string text)
    {
        AppendBounded(_events, text);
        if (_journal.Visible && _journalTabs.CurrentTab == 1) RefreshJournal();
    }

    private void RecordMessage(Message message)
    {
        AppendBounded(_messages, message with
        {
            SenderName = PartyName(message.Sender),
            RecipientName = message.Recipient == 0 ? null : PartyName(message.Recipient)
        });
        if (_journal.Visible && _journalTabs.CurrentTab == 0) RefreshJournal();
        else if (message.Sender != LocalOwner)
        {
            _unread = Math.Min(_unread + 1, JournalCapacity);
            _journalToggle.Text = $"Журнал · {_unread}";
        }
    }

    private void RefreshJournal()
    {
        bool talking = _journalTabs.CurrentTab == 0;
        _editorRow.Visible = talking && _peer != null && !_lobbyWaiting;
        if (_editorRow.Visible) RefreshRecipients();
        if (talking)
        {
            _unread = 0;
            _journalToggle.Text = "Журнал";
        }
        _journalLog.Clear();
        if (talking)
        {
            if (_messages.Count == 0) _journalLog.AddText("Сообщений пока нет.");
            foreach (var entry in _messages)
            {
                string author = entry.Sender == LocalOwner ? "Вы" : entry.SenderName ?? PartyName(entry.Sender);
                _journalLog.PushColor(FactionTint(entry.Sender).Lightened(.35f));
                _journalLog.AddText(entry.Recipient == 0 ? author :
                    $"{author} → {(entry.Recipient == LocalOwner ? "вам" : entry.RecipientName ?? PartyName(entry.Recipient))}");
                _journalLog.Pop();
                _journalLog.AddText($": {entry.Text}\n");
            }
        }
        else
        {
            if (_events.Count == 0) _journalLog.AddText("Событий пока нет.");
            foreach (var entry in _events) _journalLog.AddText(entry + "\n");
        }
    }

    private void ClearJournal()
    {
        _messages.Clear();
        _events.Clear();
        _lastMessage.Clear();
        _journalRecipients = Array.Empty<(long, string)>();
        _messageTo.Clear();
        _messageField.Clear();
        _unread = 0;
        _journalToggle.Text = "Журнал";
        CloseJournal();
    }

    private void SendMessage(long recipient, string text)
    {
        if (_peer == null || _lobbyWaiting || LocalOwner <= 0) return;
        if (IsAuthority) RouteMessage(1, recipient, text);
        else RpcId(1, nameof(ReceiveMessageOrder), recipient, text);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ReceiveMessageOrder(long recipient, string text)
    {
        if (!Multiplayer.IsServer() || _lobbyWaiting ||
            !_connectedSeats.TryGetValue(Multiplayer.GetRemoteSenderId(), out long sender)) return;
        RouteMessage(sender, recipient, text);
    }

    private void RouteMessage(long sender, long recipient, string raw)
    {
        if (recipient < 0 || recipient > LobbyCapacity || recipient == sender || raw.Length > MessageLimit) return;
        string text = CleanMessage(raw);
        if (text.Length == 0) return;
        ulong now = Time.GetTicksMsec();
        if (_lastMessage.TryGetValue(sender, out ulong last) && now - last < MessageIntervalMs)
        {
            NotifyShipment(sender, "Сообщения отправляются слишком часто", Cue.None);
            return;
        }
        _lastMessage[sender] = now;
        if (recipient > 1 && !_connectedSeats.Any(pair => pair.Value == recipient && PeerCanReceive(pair.Key)))
        {
            NotifyShipment(sender, "Игрок сейчас не подключён", Cue.None);
            return;
        }
        if (sender == 1 || recipient is 0 or 1) ReceiveChat(sender, recipient, text);
        foreach (var connection in _connectedSeats)
            if ((recipient == 0 || connection.Value == sender || connection.Value == recipient) && PeerCanReceive(connection.Key))
                RpcId(connection.Key, nameof(ReceiveChat), sender, recipient, text);
    }

    private static string CleanMessage(string raw)
    {
        var clean = new StringBuilder(raw.Length);
        foreach (var rune in raw.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune)) clean.Append(' ');
            else if (Rune.GetUnicodeCategory(rune) is not (System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format))
                clean.Append(rune.ToString());
        }
        return clean.ToString().Trim();
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ReceiveChat(long sender, long recipient, string text) => RecordMessage(new Message(sender, recipient, text));

    private void VerifyJournal()
    {
        const string sanitized = "Никель [b] ×4 🚚";
        bool clean = CleanMessage(" Никель\n[b]\u202e ×4 🚚 ") == sanitized;
        for (int i = 0; i <= JournalCapacity; i++) RecordMessage(new Message(2, 0, i.ToString()));
        bool bounded = _messages.Count == JournalCapacity && _messages.Peek().Text == "1" && _unread == JournalCapacity;
        PresentNotice("Караван доставил груз", Cue.None);
        OpenJournal();
        bool eventInJournal = _journal.Visible && _journalTabs.CurrentTab == 1 && _journalLog.GetParsedText().Contains("Караван доставил груз");
        _journalTabs.CurrentTab = 0;
        RecordMessage(new Message(2, 1, sanitized));
        bool plain = _journalLog.GetParsedText().Contains(sanitized) && _unread == 0;
        ClearJournal();
        bool reset = !_journal.Visible && _messages.Count == 0 && _events.Count == 0 && _journalToggle.Text == "Журнал";
        GD.Print($"Journal: sanitized={clean}, bounded={bounded}, event={eventInJournal}, plain={plain}, reset={reset}");
        GetTree().Quit(clean && bounded && eventInJournal && plain && reset ? 0 : 1);
    }

    private void VerifyNetworkJournal()
    {
        const string publicOffer = "Кто меняет древесину на камень?";
        const string privateOffer = "Никель за топливо";
        GetTree().CreateTimer(.65).Timeout += () => { if (LocalOwner == 1) SendMessage(0, publicOffer); };
        GetTree().CreateTimer(1.3).Timeout += () => { if (LocalOwner == 2) SendMessage(3, privateOffer); };
        GetTree().CreateTimer(1.85).Timeout += () => { if (LocalOwner == 3) SendMessage(0, "Обменяю 10 камня. Отправлю с охраной."); };
        bool capture = OS.GetCmdlineUserArgs().Contains("--capture-network-journal");
        bool imageSaved = !capture;
        if (capture)
        {
            GetTree().CreateTimer(2).Timeout += () => OpenJournal(compose: true);
            GetTree().CreateTimer(2.85).Timeout += () => imageSaved = WriteScreen("Kuzua-journal.png");
        }
        GetTree().CreateTimer(3.5).Timeout += () =>
        {
            long seat = LocalOwner;
            bool publicReceived = _messages.Count(m => m is { Sender: 1, Recipient: 0 } && m.Text == publicOffer) == 1;
            bool privateReceived = _messages.Count(m => m is { Sender: 2, Recipient: 3 } && m.Text == privateOffer) == 1;
            bool correctAudience = privateReceived == (seat is 2 or 3);
            GD.Print($"Journal network: seat={seat}, public={publicReceived}, privateReceived={privateReceived}, correctAudience={correctAudience}");
            int result = publicReceived && correctAudience && imageSaved ? 0 : 1;
            if (seat == 1) GetTree().CreateTimer(2).Timeout += () => QuitWithAudio(result);
            else QuitWithAudio(result);
        };
    }

    private void CaptureJournal()
    {
        _partyNames = new[] { "Северный", "Лесной край", "Речная долина" };
        OpenJournal();
        _journalTabs.CurrentTab = 0;
        RecordMessage(new Message(2, 0, "У нас есть лишние доски. Кто меняет их на камень?"));
        RecordMessage(new Message(1, 2, "Могу отправить 10 камня. Повозку проведу с охраной."));
        RecordMessage(new Message(2, 1, "Договорились. Отправляю доски к вашему складу."));
        GetTree().CreateTimer(2).Timeout += () => CaptureScreen("Kuzua-journal.png");
    }
}
