// Chat: the team chat of Lanternfish Studio, a made-up design studio. Four channels and three people to talk to, each
// with history going back days: scroll up and older messages load above without moving what you're reading. The team
// talks while you watch, typing first; a channel you aren't in counts what you've missed, and one you've scrolled up in
// offers a way back to the latest. Send with Enter (Shift+Enter for a new line), reply to a message, react to one.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class GalleryApp
{
    private const int ChYou = 0, ChPage = 16;

    private sealed class ChMessage
    {
        public int Id, Who, ReplyTo = -1;
        public string Text = "";
        public double At;            // seconds from the start of today; negative for days before
        public int Hearts, Checks;   // others' reactions
        public bool MyHeart, MyCheck;
        public bool Seen;            // one of yours someone has read
    }

    private sealed class ChChannel
    {
        public string Name = "", Topic = "", Placeholder = "";
        public bool Direct;
        public int With;             // a direct message: who with
        public int[] Members = [];
        public string MembersTip = "";
        public readonly List<ChMessage> Messages = new(256);
        public readonly ListRows Rows = new(44, 256);
        public readonly TextEditor Draft = new(2000) { Multiline = true, EnterSends = true };
        public readonly KeyState Keys = new();
        public int Unread, NewBelow, OlderPages, Seed, Back, Said, Answered; // lines of history, live and replies used so far
        public bool Loading;
        public double LoadDue;
        public double OldestAt;
    }

    private static readonly string[] ChPeople = ["You", "Ines Duarte", "Tomasz Wilk", "Amara Obi", "Felix Brandt", "Noor Haddad", "Kit Larsen"];
    private static readonly string[] ChFirst = ["You", "Ines", "Tomasz", "Amara", "Felix", "Noor", "Kit"];
    // Made once, so drawing who is typing, replying or has seen allocates nothing.
    private static readonly string[] ChTyping = Array.ConvertAll(ChFirst, f => f + " is typing…");
    private static readonly string[] ChReplying = Array.ConvertAll(ChFirst, f => "Replying to " + f);
    private static readonly string[] ChSeenBy = Array.ConvertAll(ChFirst, f => "Seen by " + f);
    private static readonly string[] ChInitials = ["YO", "ID", "TW", "AO", "FB", "NH", "KL"];
    private static readonly ColorF[] ChColours =
    [
        ColorF.FromRgb(0x6366F1), ColorF.FromRgb(0xF2506A), ColorF.FromRgb(0x2BB894), ColorF.FromRgb(0xF29A16),
        ColorF.FromRgb(0x4F8CFF), ColorF.FromRgb(0xA855F7), ColorF.FromRgb(0x14A894),
    ];
    private static readonly string[] ChDays = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];

    // Each channel's history, oldest first: who said it (an index into ChPeople), a bar, then what they said.
    // It's read back a page at a time as you scroll up, and runs out at the start of the channel.
    private static readonly string[][] ChLines =
    [
        [
            "5|Hello and welcome to the studio's new chat. Lunch, news and the odd plant delivery go here.",
            "1|At last. Goodbye, email chain called RE: RE: RE: biscuits.",
            "4|Moved the old shared calendar over too. Meeting rooms are bookable from here now.",
            "2|Does it tell me when someone's nicked the big room?",
            "4|It tells you who. What you do with that is up to you.",
            "3|Pinning the wifi password in the channel details, since everyone asks.",
            "5|Reminder that Friday's lunch is on the studio. Put your order in the sheet by Thursday.",
            "2|Is the Thai place still doing the green curry?",
            "5|Ordered it for you already, Tomasz. You've had it four weeks running.",
            "2|I contain multitudes, and also curry.",
            "1|Who left the blue umbrella in the meeting room? It's been there a week.",
            "3|Mine. I keep forgetting it because it never rains when I leave.",
            "4|The printer is out of A3 again. I've ordered more, it comes tomorrow.",
            "1|Thanks Felix. The Fernhill boards need printing by Wednesday.",
            "5|Everyone, please welcome Kit! Kit joins us as a motion designer.",
            "6|Hi everyone, glad to be here. Still learning where the good mugs are.",
            "3|Top shelf, left. Don't take the one with the fox on it, that's Noor's.",
            "5|It's true. There would be consequences.",
            "6|Noted. Fox mug is sacred.",
            "2|Welcome Kit! Ask me anything about the build setup, I'm sorry in advance.",
            "4|Heads up: the building's fire alarm test is at 11 on Wednesday.",
            "1|Studio quiz night moved to the 28th, same place.",
            "3|Same team as last time? We came fourth, which is our best yet.",
            "2|We came fourth out of five.",
            "3|Fourth is fourth.",
            "5|Can someone with keys let the plant delivery in around three?",
            "4|On it.",
            "5|Thanks!",
            "4|There are eleven plants. I was told there would be four.",
            "5|Ah. I may have ticked the wrong box. They're very nice plants though.",
            "1|The big fern can go by my desk, I'll look after it.",
            "6|Can I have the small spiky one? It looks like how I feel before coffee.",
            "4|Morning all. Coffee machine on the second floor is fixed, at last.",
            "2|Hero.",
            "1|Felix, you have saved this studio.",
            "4|It was a blocked filter. I'm not taking questions.",
            "5|Client drinks for Harbour Street are on Thursday at six, all welcome.",
            "3|Do they still have the little fried olives?",
            "5|I've asked. Twice.",
            "2|Has anyone got a spare USB-C cable? Mine's given up.",
            "6|Drawer under the printer, there's a tangle of them.",
            "2|Found one. Also found a stapler from 2019 and a single glove.",
        ],
        [
            "1|I've put three directions for the Fernhill rebrand on the board. Keen to hear which one you'd push.",
            "3|The second one. The serif in the wordmark feels like the school without being stuffy.",
            "2|Agree on two, but the green reads as a bank at small sizes.",
            "1|Trying a warmer green now, will post in an hour.",
            "1|Here's the warmer one. Checked it on the sign mockup and the letterhead.",
            "3|That's the one. Can we see it on the minibus too?",
            "1|Ha, yes. Give me till after lunch.",
            "4|How does it hold up in one colour? They print the newsletter in black only.",
            "1|Holds up fine. The crest needed a thicker outline, done.",
            "3|Type review for the Harbour Street menus at four, anyone welcome.",
            "2|Could we try the menu with prices aligned right? It scans better on the long dishes.",
            "3|Good call, updated.",
            "6|Should the dish names be in the italic? It feels a bit fancy for fish and chips.",
            "3|You're right. Roman for the dishes, italic only for the specials.",
            "2|Much better. It reads like a menu now, not a wedding invite.",
            "3|Icons for the app are in the shared folder, 24 and 32 px, outline and filled.",
            "1|These are lovely. The filled bell feels a touch heavy next to the rest.",
            "3|Thinned it by half a pixel, have another look.",
            "1|Perfect.",
            "4|Is anyone using the old icon set still? Thinking of deleting it from the library.",
            "2|The Bluewater booking flow uses three of them. Give me a day to swap them.",
            "4|No rush.",
            "6|First go at the app intro animation is up. Be gentle.",
            "3|Oh this is nice. The way the logo draws itself in is lovely.",
            "1|Agree. Maybe a touch long?",
            "6|It's 1.8 s. I'll try shorter.",
            "2|Can it skip on the second launch? People only need to see it once.",
            "6|Yes, I'll hand you a short version for every launch after the first.",
            "3|Colour check on the Harbour Street posters: the red is printing a bit orange.",
            "4|That'll be the paper. The uncoated stock eats the red.",
            "3|Tried coated, much closer. Going with that.",
            "1|Fernhill want to see it on the uniforms now. I'll mock it up this week.",
            "2|The scope creep is strong with this one.",
            "1|It's a good kind of creep. They're paying for it.",
            "3|Spacing on the Bluewater homepage feels tight between sections. Am I imagining it?",
            "2|Not imagining it. I'll bump it from 48 to 64.",
            "3|So much better, thank you.",
        ],
        [
            "5|Launch plan for the Bluewater Dental site is in the doc. Go-live is Tuesday at nine.",
            "2|Copy is signed off apart from the fees page, they're checking the prices.",
            "5|Photos from the shoot came back. Twelve usable, two great.",
            "4|Can I have the two great ones for the homepage? Full width.",
            "5|They're in the folder, marked hero.",
            "4|Redirects from the old site are mapped. 214 of them, which is a lot for a dental practice.",
            "2|Half of them are blog posts about flossing from 2014.",
            "5|Keep them. Someone, somewhere, still needs flossing advice.",
            "2|Booking widget passes on mobile now. The date picker was the last thing.",
            "4|Nice. What was wrong with it?",
            "2|It opened behind the keyboard on small phones. It scrolls into view now.",
            "5|Fees page is in. One typo, fixed.",
            "4|Lighthouse score is 91 on mobile. The hero image is the heavy bit.",
            "2|I'll serve a smaller one to phones.",
            "4|98 now. Lovely.",
            "5|Staging is up to date if anyone wants a last click around.",
            "2|Found one: the map on the contact page doesn't load on Safari.",
            "4|Fixed, it was the old embed code.",
            "5|Client asked if the opening hours can show bank holidays differently.",
            "2|They can. I'll add a note field per day.",
            "5|Thank you. They were very happy about that.",
            "4|Contact form emails were going to the old practice manager. Updated.",
            "5|Good catch, she left in March.",
            "2|Cookie banner only asks for what we actually use now. It's just the one cookie.",
            "5|The client asked why the banner is so small. I've explained this is a good thing.",
            "5|Let's freeze changes at five tomorrow.",
            "4|Agreed. I'll do the DNS switch Tuesday at 8:45.",
            "2|Rollback plan is in the doc too, just in case.",
            "5|Thanks both. Fingers crossed for a boring Tuesday.",
        ],
        [
            "3|Anyone else hear the seagull on the roof? It's been at it all morning.",
            "2|It's been there three days. I think it lives here now.",
            "6|Naming it Gerald.",
            "1|Gerald suits him.",
            "5|Recommendations for a podcast for the train? Something not about design.",
            "4|The one about lighthouse keepers. Weirdly calming.",
            "3|Seconding lighthouse keepers. Episode four, the one with the storm.",
            "1|Bake-off results: Amara's lemon drizzle wins, by a lot.",
            "2|I demand a recount.",
            "3|Your carrot cake was lovely, Tomasz. It was just also a bit raw in the middle.",
            "2|It was meant to be a pudding.",
            "5|Pictures from the walk on Saturday are in the shared album.",
            "6|That view from the top was worth the hill.",
            "4|My legs disagree.",
            "3|Gerald is back.",
            "6|He's brought a chip.",
            "1|Living his best life.",
            "2|Has anyone tried the new bakery on the corner?",
            "5|The cinnamon buns are dangerous. I've had three this week.",
            "4|It's Tuesday.",
            "5|I know what day it is, Felix.",
        ],
        [
            "1|Have you got a minute for the Fernhill feedback?",
            "0|Sure, what's up?",
            "1|They loved the warmer green. Head teacher wants it on the uniforms too.",
            "0|Ha, that escalated. I'll do a quick mockup.",
            "1|No rush, they meet again on the 30th.",
            "0|Sent the mockups over. Let me know before they go to the school.",
            "1|These look great, sending now.",
            "1|They want the crest a bit bigger on the jumpers. Doable?",
            "0|Doable. I'll send a new one this afternoon.",
            "1|You're a star.",
        ],
        [
            "4|Could you look at the redirects before Tuesday? Just the top fifty.",
            "0|Sure, after lunch.",
            "4|Thanks. The old blog ones are the odd ones.",
            "0|Done. Three went to the wrong page, fixed in the sheet.",
            "4|Legend.",
            "4|Are you in on Tuesday morning? I'd like someone around when the DNS switches.",
            "0|I'll be in from eight.",
            "4|Perfect. I'll bring pastries.",
        ],
        [
            "6|Hi! Ines said you're the one to ask about the brand library?",
            "0|That's me. What do you need?",
            "6|Where do the logo files live? I can only find PNGs.",
            "0|Brand, then Masters. SVGs are all in there.",
            "6|Found them, thanks!",
            "6|Is the animation for the app intro too long? I've got it at 1.8 s.",
            "0|Feels a bit long. Try 1.2 and ease out harder at the end.",
            "6|Much better at 1.2. Sending the new file.",
            "0|Lovely. Ship it.",
        ],
    ];

    // What people say on their own while you watch, by channel.
    private static readonly string[][] ChLive =
    [
        ["Lunch is here, it's in the kitchen.", "Anyone seen the HDMI adapter? The small one.", "Fire alarm test in five minutes, don't panic.",
         "Who's in tomorrow? Thinking of booking the big room.", "Biscuits in the kitchen, help yourselves."],
        ["Posted the minibus mockup, have a look.", "Should the footer use the light or the dark logo?", "Tweaked the spacing on the menu headings.",
         "New icon set uploaded, filled ones redrawn.", "Does anyone have the brand fonts licence handy?"],
        ["Fees page approved by the client.", "Lighthouse score is 98 on mobile now.", "The booking emails go out from the right address now.",
         "One more redirect found, added it.", "Staging updated with the new photos."],
        ["Gerald has a friend now.", "It's raining sideways out there.", "Someone left cake by the printer.", "Quiz night team name ideas?"],
        ["Quick one: is the uniform mockup ready?", "They asked about a mascot. Your call.", "Thanks for this morning."],
        ["The DNS switch is set for 8:45.", "Can you check the contact form gets through?", "All good on my side."],
        ["Rendering the outro now.", "Does the logo sting need sound?", "Sent you the 60 fps version."],
    ];

    // Replies to what you send, by channel.
    private static readonly string[][] ChReplies =
    [
        ["Sounds good!", "Ha, fair.", "Noted, thanks.", "Good to know."],
        ["Nice, I like that.", "Let's try it and see.", "Agreed, go for it.", "Hmm, can you post a screenshot?"],
        ["On it.", "Thanks, adding it to the doc.", "Good catch.", "Will check after lunch."],
        ["Ha!", "Same.", "Honestly, yes.", "Gerald approves."],
        ["Perfect, thank you.", "Great, I'll let them know.", "Sounds good."],
        ["Brilliant.", "Thanks, all sorted then.", "Will do."],
        ["Love it.", "Trying that now.", "Good shout."],
    ];

    private ChChannel[]? _chs;
    private int _ch, _chNextId = 1, _chReplyTo = -1, _chFlash = -1;
    private double _chClock, _chStart = double.NaN, _chNext, _chLiveAt = 2, _chTypingUntil, _chFlashUntil; // _chLiveAt: when someone next starts typing, on the chat clock
    private int _chTypingWho, _chTypingIn = -1;
    private bool _chTypingReply;
    private uint _chRng = 0x9E3779B9;

    private float ChRand()
    {
        uint x = _chRng;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _chRng = x;
        return x / 4294967296f;
    }

    private static ChChannel ChMake(string name, string topic, int seed, int[] members) => new()
    {
        Name = name, Topic = topic, Seed = seed, Members = members, Placeholder = "Message #" + name, MembersTip = $"{members.Length + 1} members",
    };

    private void ChInit()
    {
        _chs =
        [
            ChMake("general", "Studio news, lunch, and the plant delivery", 0, [1, 2, 3, 4, 5, 6]),
            ChMake("design", "Work in progress: post early, post often", 1, [1, 2, 3, 4, 6]),
            ChMake("launch", "Bluewater Dental site: go-live Tuesday 9:00", 2, [2, 4, 5]),
            ChMake("random", "Gerald the seagull and other news", 3, [1, 2, 3, 4, 5, 6]),
            new() { Name = "Ines Duarte", Direct = true, With = 1, Seed = 4, Members = [1], Placeholder = "Message Ines" },
            new() { Name = "Felix Brandt", Direct = true, With = 4, Seed = 5, Members = [4], Placeholder = "Message Felix" },
            new() { Name = "Kit Larsen", Direct = true, With = 6, Seed = 6, Members = [6], Placeholder = "Message Kit" },
        ];
        _ch = 1;
        foreach (ChChannel c in _chs)
        {
            c.OldestAt = 9.5 * 3600;
            ChOlder(c, ChPage);
            c.Rows.Reset(c.Messages.Count);
        }
        _chs[0].Unread = 3;
        _chs[3].Unread = 1;
        _chs[5].Unread = 2;
    }

    // Up to count older messages above the oldest one, walking back through the channel's history: through the
    // day, and into the days before.
    private void ChOlder(ChChannel c, int count)
    {
        string[] lines = ChLines[c.Seed];
        count = Math.Min(count, lines.Length - c.Back);
        var older = new ChMessage[count];
        double at = c.OldestAt;
        for (int k = count - 1; k >= 0; k--)
        {
            // Runs of a few messages minutes apart; now and then an hour or two, or the evening before.
            float r = ChRand();
            at -= r < 0.55f ? 40 + ChRand() * 200 : r < 0.9f ? 900 + ChRand() * 4000 : 9 * 3600 + ChRand() * 9000;
            string line = lines[lines.Length - 1 - c.Back++];
            older[k] = new ChMessage
            {
                Id = _chNextId++, Who = line[0] - '0', Text = line.Substring(2), At = at, Seen = true,
                Hearts = ChRand() < 0.12f ? 1 + (int)(ChRand() * Math.Min(3, c.Members.Length)) : 0, Checks = ChRand() < 0.08f ? 1 : 0,
            };
        }
        c.OldestAt = at;
        c.OlderPages = (lines.Length - c.Back + ChPage - 1) / ChPage;
        c.Messages.InsertRange(0, older);
    }

    // Someone in the channel other than the last to speak (now and then, you).
    private int ChPick(ChChannel c, int not)
    {
        for (int tries = 0; tries < 8; tries++)
        {
            int who = ChRand() < 0.15f ? ChYou : c.Members[(int)(ChRand() * c.Members.Length)];
            if (who != not) return who;
        }
        return c.Members[0];
    }

    private double ChatNextTick() => _chs == null || _page != Page.Chat ? double.PositiveInfinity : _chNext;

    private void ChatTick(double now)
    {
        if (_chs == null || _page != Page.Chat || now < _chNext) return;
        if (double.IsNaN(_chStart))
        {
            _chStart = now - 14.25 * 3600; // a quarter past two in the afternoon
            _chLiveAt = 14.25 * 3600 + 2;
        }
        _chClock = now - _chStart;
        _chNext = now + 0.25;

        foreach (ChChannel c in _chs)
            if (c.Loading && _chClock >= c.LoadDue)
            {
                // History arrives: above what is being read, which stays put.
                int before = c.Messages.Count;
                ChOlder(c, ChPage);
                c.Loading = false;
                c.Rows.Insert(0, c.Messages.Count - before);
            }

        if (_chTypingIn >= 0 && _chClock >= _chTypingUntil)
        {
            ChChannel c = _chs[_chTypingIn];
            string[] say = _chTypingReply ? ChReplies[c.Seed] : ChLive[c.Seed];
            ChPost(_chTypingIn, _chTypingWho, say[(_chTypingReply ? c.Answered++ : c.Said++) % say.Length]); // in turn, so none comes twice running
            // Whoever answered has read what you sent.
            if (_chTypingReply)
                for (int i = c.Messages.Count - 2; i >= 0 && c.Messages[i].Who == ChYou; i--) c.Messages[i].Seen = true;
            _chTypingIn = -1;
            _chLiveAt = _chClock + 4 + ChRand() * 6;
        }
        else if (_chTypingIn < 0 && _chClock >= _chLiveAt)
        {
            // Someone starts typing somewhere: here more often than elsewhere.
            int at = ChRand() < 0.55f ? _ch : (int)(ChRand() * _chs.Length);
            ChChannel c = _chs[at];
            _chTypingIn = at;
            _chTypingWho = c.Direct ? c.With : ChPick(c, c.Messages.Count > 0 ? c.Messages[^1].Who : -1);
            if (_chTypingWho == ChYou) _chTypingWho = c.Members[0];
            _chTypingReply = false;
            _chTypingUntil = _chClock + 1.6 + ChRand() * 2;
        }
        if (_chFlash >= 0 && _chClock >= _chFlashUntil) _chFlash = -1;
    }

    private void ChPost(int channel, int who, string text, int replyTo = -1)
    {
        ChChannel c = _chs![channel];
        c.Messages.Add(new ChMessage { Id = _chNextId++, Who = who, Text = text, At = _chClock, ReplyTo = replyTo });
        c.Rows.Add();
        if (who == ChYou) return;
        if (channel != _ch) c.Unread++;
        else if (!c.Rows.AtEnd) c.NewBelow++;
    }

    private ChMessage? ChFind(ChChannel c, int id)
    {
        foreach (ChMessage m in c.Messages)
            if (m.Id == id) return m;
        return null;
    }

    private int ChIndex(ChChannel c, int id)
    {
        for (int i = 0; i < c.Messages.Count; i++)
            if (c.Messages[i].Id == id) return i;
        return -1;
    }

    private void ChatPage(Ui<Msg> ui)
    {
        if (_chs == null) ChInit();
        Theme t = ui.Theme;
        Header(ui, "SHOWCASE", "Chat",
            "The team chat of a small design studio. Scroll up and older messages load above without moving what you're reading. People talk while you watch; channels you're not in count what you missed. Enter sends, Shift+Enter starts a new line; hover a message to react or reply.");
        using (ui.Row().Key(2).FillWidth().Height(680).Radius(Look.CardRadius).Fill(t.Surface).Border(1, t.Border).Clip()
            .Shadow(0, 1, 2, new ColorF(0, 0, 0, t.IsDark ? 0.25f : 0.04f)).Begin())
        {
            ChSidebar(ui, 1, t);
            ui.Box().Key(2).Width(1).FillHeight().Fill(t.Border).Role(Role.Decoration);
            ChConversation(ui, 3, t);
        }
    }

    private void ChSidebar(Ui<Msg> ui, int key, Theme t)
    {
        using (ui.Column().Key(key).Width(248).FillHeight().Padding(new Edges(12, 16, 12, 12)).Gap(2).Fill(t.Background.WithAlpha(0.5f))
            .Role(Role.Group).Label("Conversations").Begin())
        {
            using (ui.Row().Key(1).FillWidth().Gap(10).AlignItems(Align.Center).Padding(new Edges(6, 0, 6, 12)).Begin())
            {
                using (ui.Box().Key(1).Size(30, 30).Radius(9).LinearGradient(ColorF.FromRgb(0x14A894).ReadableOn(ColorF.White), ColorF.FromRgb(0x4F8CFF).ReadableOn(ColorF.White), 135).Center()
                    .Role(Role.Decoration).Begin())
                    ui.Text("L").Key(1).Bold().TextColor(ColorF.White);
                using (ui.Column().Key(2).Gap(1).Begin())
                {
                    ui.Text("Lanternfish Studio").Key(1).Bold();
                    ui.Text("7 people").Key(2).FontSize(Look.Caption).TextColor(t.MutedText);
                }
            }
            ui.Text("CHANNELS").Key(2).FontSize(Look.Caption - 1).Bold().TextColor(t.MutedText).Padding(new Edges(8, 8, 8, 4));
            for (int i = 0; i < 4; i++) ChEntry(ui, 10 + i, t, i);
            ui.Text("DIRECT MESSAGES").Key(3).FontSize(Look.Caption - 1).Bold().TextColor(t.MutedText).Padding(new Edges(8, 16, 8, 4));
            for (int i = 4; i < _chs!.Length; i++) ChEntry(ui, 10 + i, t, i);
        }
    }

    private void ChEntry(Ui<Msg> ui, int key, Theme t, int i)
    {
        ChChannel c = _chs![i];
        bool on = i == _ch, unread = c.Unread > 0;
        using (ui.Row().Key(key).FillWidth().Height(34).Gap(10).Padding(8, 0).Radius(8).AlignItems(Align.Center)
            .Fill(on ? t.Selection : ColorF.Transparent).HoverFill(on ? t.Selection : t.Hover).PressedFill(t.Pressed)
            .OnClick(new Msg(Act.ChOpen, i)).Role(Role.Tab).Selected(on).Label(c.Name).Begin())
        {
            if (c.Direct)
                using (ui.Box().Key(1).Size(22, 22).Role(Role.Decoration).Begin())
                {
                    ChFace(ui, 1, c.With, 22);
                    ui.Box().Key(2).Absolute(15, 15).Size(9, 9).Radius(5).Fill(c.With == 6 ? t.Warning : t.Success).Border(2, t.Surface);
                }
            else ui.Icon(Look.Hash).Key(1).Size(16, 16).TextColor(unread || on ? t.Text : t.MutedText).Role(Role.Decoration);
            ui.Text(c.Name).Key(2).Grow().Ellipsis().Bold(unread).TextColor(unread || on ? t.Text : t.MutedText);
            if (unread)
                ui.Text($"{c.Unread}").Key(3).FontSize(Look.Caption).Bold().Padding(7, 1).Radius(9).Fill(t.Accent).TextColor(t.OnAccent)
                    .Transition(Transition.Zoom()).Label("unread");
        }
    }

    private static Element<Msg> ChFace(Ui<Msg> ui, int key, int who, float size)
    {
        Element<Msg> face = ui.Box().Key(key).Size(size, size).Radius(size / 2).Fill(ChColours[who].ReadableOn(ColorF.White)).Center().Role(Role.Decoration);
        using (face.Begin())
            ui.Text(ChInitials[who]).Key(1).FontSize(size * 0.36f).Bold().TextColor(ColorF.White);
        return face;
    }

    private void ChConversation(Ui<Msg> ui, int key, Theme t)
    {
        ChChannel c = _chs![_ch];
        using (ui.Column().Key(key).Share().FillHeight().Begin())
        {
            // Who and what this is.
            using (ui.Row().Key(1).FillWidth().Height(60).Padding(20, 0).Gap(12).AlignItems(Align.Center).Begin())
            {
                if (c.Direct) ChFace(ui, 1, c.With, 30);
                else ui.Icon(Look.Hash).Key(1).Size(20, 20).TextColor(t.MutedText).Role(Role.Decoration);
                using (ui.Column().Key(2).Grow().Gap(2).Begin())
                {
                    ui.Text(c.Name).Key(1).FontSize(Look.Lead).Bold();
                    if (c.Direct) ui.Text(c.With == 6 ? "Away · back at four" : "Active now").Key(2).FontSize(Look.Caption).TextColor(t.MutedText);
                    else ui.Text(c.Topic).Key(2).FontSize(Look.Caption).TextColor(t.MutedText).Ellipsis();
                }
                if (!c.Direct)
                    using (ui.Box().Key(3).Size(26 + 18 * (Math.Min(4, c.Members.Length) - 1), 26).Tooltip(c.MembersTip).Begin())
                        for (int m = 0; m < Math.Min(4, c.Members.Length); m++)
                            ChFace(ui, m + 1, c.Members[m], 26).Absolute(18 * m, 0).Border(2, t.Surface);
            }
            ui.Box().Key(2).FillWidth().Height(1).Fill(t.Border).Role(Role.Decoration);

            // The messages, and over them the history loading at the top and the way back to the latest at the bottom.
            using (ui.Column().Key(3).FillWidth().Grow().Begin())
            {
                using (ChildScope<Msg> rows = ui.Column().Key("chat-list").FillWidth().Grow().Padding(new Edges(0, 12, 0, 8)).Scrollbars()
                    .Virtualize(c.Rows, new Msg(Act.ChEdges)).StickToEnd().Role(Role.List).Label("Messages").Begin())
                    for (int i = rows.First; i < rows.End; i++) ChRow(ui, t, c, i);
                if (c.Loading)
                    using (ui.Row().Key(2).Pin(Align.Center, Align.Start, 0, 12).Gap(8).Padding(12, 6).Radius(16).Fill(t.Surface).Border(1, t.Border).AlignItems(Align.Center)
                        .Shadow(0, 2, 8, new ColorF(0, 0, 0, 0.12f)).Transition(Transition.Fade()).Begin())
                    {
                        ui.Spinner().Key(1).Size(14, 14).Label("Loading");
                        ui.Text("Loading earlier messages").Key(2).FontSize(Look.Small).TextColor(t.MutedText);
                    }
                if (!c.Rows.AtEnd)
                    using (ui.Row().Key(3).Pin(Align.Center, Align.End, 0, -14).Gap(8).Padding(14, 8).Radius(18).Fill(c.NewBelow > 0 ? t.Accent : t.Surface).Border(1, c.NewBelow > 0 ? t.Accent : t.Border)
                        .HoverFill(c.NewBelow > 0 ? ColorF.Over(t.Accent, t.Hover) : t.Hover).AlignItems(Align.Center).Shadow(0, 2, 10, new ColorF(0, 0, 0, 0.16f))
                        .OnClick(new Msg(Act.ChLatest)).Role(Role.Button).Label("Jump to latest").Transition(Transition.Slide(TransitionEdge.Bottom)).Begin())
                    {
                        ColorF ink = c.NewBelow > 0 ? t.OnAccent : t.Text;
                        ui.Icon(Look.Arrow).Key(1).Size(14, 14).Rotate(90).TextColor(ink).Role(Role.Decoration);
                        if (c.NewBelow > 0) ui.Text($"{c.NewBelow} new {(c.NewBelow == 1 ? "message" : "messages")}").Key(2).FontSize(Look.Small).Bold().TextColor(ink);
                        else ui.Text("Jump to latest").Key(2).FontSize(Look.Small).Bold().TextColor(ink);
                    }
            }

            ChComposer(ui, 4, t, c);
        }
    }

    // A message: the day it starts if it's the first that day, then who and when unless it follows on from the same person.
    private void ChRow(Ui<Msg> ui, Theme t, ChChannel c, int i)
    {
        ChMessage m = c.Messages[i];
        ChMessage? prev = i > 0 ? c.Messages[i - 1] : null;
        int day = (int)Math.Floor(m.At / 86400);
        bool newDay = prev == null || (int)Math.Floor(prev.At / 86400) != day;
        bool follows = !newDay && prev!.Who == m.Who && m.At - prev.At < 300 && m.ReplyTo < 0;
        Span<char> b = stackalloc char[40];
        using (ui.Column().Key(m.Id).FillWidth().Begin())
        {
            if (i == 0 && c.OlderPages == 0) ChStart(ui, t, c);
            if (newDay)
                using (ui.Row().Key(1).FillWidth().Padding(20, 14).Gap(12).AlignItems(Align.Center).Role(Role.Decoration).Begin())
                {
                    ui.Box().Key(1).Grow().Height(1).Fill(t.Border);
                    ui.Text(ChDay(b, day)).Key(2).FontSize(Look.Caption).Bold().TextColor(t.MutedText);
                    ui.Box().Key(3).Grow().Height(1).Fill(t.Border);
                }
            bool lit = m.Id == _chFlash;
            using (ui.Row().Key(2).FillWidth().Padding(new Edges(20, follows ? 2 : 8, 20, 2)).Gap(12).AlignItems(Align.Start)
                .Fill(lit ? t.Accent.WithAlpha(0.14f) : ColorF.Transparent).HoverFill(lit ? t.Accent.WithAlpha(0.14f) : t.Hover)
                .Animate(t.Spring).Role(Role.ListItem).Label(m.Text).Begin())
            {
                if (follows)
                    ui.Text(ChTime(b, m.At)).Key(1).Width(36).FontSize(Look.Caption - 1).TextColor(t.MutedText).ShowOnHover()
                        .TextAlign(TextAlign.End).Padding(new Edges(0, 2, 0, 0));
                else ChFace(ui, 1, m.Who, 36);
                using (ui.Column().Key(2).Grow().Gap(3).Begin())
                {
                    if (!follows)
                        using (ui.Row().Key(1).Gap(8).AlignItems(Align.End).Begin())
                        {
                            ui.Text(ChPeople[m.Who]).Key(1).Bold();
                            ui.Text(ChTime(b, m.At)).Key(2).FontSize(Look.Caption).TextColor(t.MutedText);
                        }
                    if (m.ReplyTo >= 0 && ChFind(c, m.ReplyTo) is { } quoted)
                        using (ui.Row().Key(2).Gap(8).Padding(10, 6).Radius(8).Fill(t.Track).HoverFill(t.Hover).MaxWidth(520)
                            .OnClick(new Msg(Act.ChQuote, m.ReplyTo)).Role(Role.Link).Label("Go to the message replied to").Begin())
                        {
                            ui.Box().Key(1).Width(3).Height(32).Radius(2).Fill(ChColours[quoted.Who]).Role(Role.Decoration);
                            using (ui.Column().Key(2).Grow().Gap(1).Begin())
                            {
                                ui.Text(ChPeople[quoted.Who]).Key(1).FontSize(Look.Caption).Bold();
                                ui.Text(quoted.Text).Key(2).FontSize(Look.Small).TextColor(t.MutedText).Ellipsis();
                            }
                        }
                    ui.Text(m.Text).Key(3).Wrap().LineHeight(1.4f).MaxWidth(620).Selectable();
                    int hearts = m.Hearts + (m.MyHeart ? 1 : 0), checks = m.Checks + (m.MyCheck ? 1 : 0);
                    if (hearts + checks > 0)
                        using (ui.Row().Key(4).Gap(6).Padding(new Edges(0, 2, 0, 0)).Begin())
                        {
                            if (hearts > 0) ChReaction(ui, 1, t, Look.Heart, hearts, m.MyHeart, new Msg(Act.ChHeart, m.Id));
                            if (checks > 0) ChReaction(ui, 2, t, Look.Check, checks, m.MyCheck, new Msg(Act.ChCheck, m.Id));
                        }
                    if (m.Who == ChYou && i == c.Messages.Count - 1)
                        ui.Text(m.Seen ? (c.Direct ? ChSeenBy[c.With] : "Seen") : "Sent").Key(5).FontSize(Look.Caption).TextColor(t.MutedText);
                }
                // On hover: react or reply.
                using (ui.Row().Key(3).Gap(2).Padding(2).Radius(8).Fill(t.Surface).Border(1, t.Border).ShowOnHover()
                    .Shadow(0, 1, 4, new ColorF(0, 0, 0, 0.1f)).Begin())
                {
                    ChTool(ui, 1, t, Look.Heart, "Love", new Msg(Act.ChHeart, m.Id));
                    ChTool(ui, 2, t, Look.Check, "Done", new Msg(Act.ChCheck, m.Id));
                    ChTool(ui, 3, t, Look.Undo, "Reply", new Msg(Act.ChReply, m.Id));
                }
            }
        }
    }

    private static void ChStart(Ui<Msg> ui, Theme t, ChChannel c)
    {
        using (ui.Column().Key(9).FillWidth().Padding(new Edges(20, 20, 20, 10)).Gap(6).Begin())
        {
            if (c.Direct) ChFace(ui, 1, c.With, 52);
            else
                using (ui.Box().Key(1).Size(52, 52).Radius(14).Fill(t.Track).Center().Role(Role.Decoration).Begin())
                    ui.Icon(Look.Hash).Key(1).Size(26, 26).TextColor(t.MutedText);
            // Each its own ui.Text($"…"): an interpolation inside a ?: is made into a string first, every render.
            Element<Msg> title, about;
            if (c.Direct)
            {
                title = ui.Text(c.Name);
                about = ui.Text($"This is the start of your messages with {c.Name}.");
            }
            else
            {
                title = ui.Text($"Welcome to #{c.Name}");
                about = ui.Text($"This is the start of #{c.Name}. {c.Topic}.");
            }
            title.Key(2).FontSize(Look.Heading + 4).Bold();
            about.Key(3).TextColor(t.MutedText).Wrap();
        }
    }

    private static void ChReaction(Ui<Msg> ui, int key, Theme t, GpuCs.Imaging.VectorPath icon, int count, bool mine, Msg click)
    {
        using (ui.Row().Key(key).Gap(5).Padding(8, 3).Radius(12).AlignItems(Align.Center)
            .Fill(mine ? t.Accent.WithAlpha(0.14f) : t.Track).Border(1, mine ? t.Accent : ColorF.Transparent).HoverFill(mine ? t.Accent.WithAlpha(0.22f) : t.Hover)
            .OnClick(click).Role(Role.Button).Selected(mine).Label(icon == Look.Heart ? "Love" : "Done").Transition(Transition.Zoom()).Begin())
        {
            ui.Icon(icon).Key(1).Size(12, 12).TextColor(mine ? t.Readable(t.Accent, t.Accent.WithAlpha(0.14f)) : t.Readable(t.MutedText, t.Track)).Role(Role.Decoration);
            ui.Text($"{count}").Key(2).FontSize(Look.Caption).Bold().TextColor(mine ? t.Readable(t.Accent, t.Accent.WithAlpha(0.14f)) : t.Readable(t.MutedText, t.Track));
        }
    }

    private static void ChTool(Ui<Msg> ui, int key, Theme t, GpuCs.Imaging.VectorPath icon, string tip, Msg click)
    {
        using (ui.Box().Key(key).Size(28, 28).Radius(6).Center().HoverFill(t.Hover).PressedFill(t.Pressed).OnClick(click)
            .Role(Role.Button).Label(tip).Tooltip(tip).Begin())
            ui.Icon(icon).Key(1).Size(15, 15).TextColor(t.MutedText).Role(Role.Decoration);
    }

    private void ChComposer(Ui<Msg> ui, int key, Theme t, ChChannel c)
    {
        using (ui.Column().Key(key).FillWidth().Padding(new Edges(20, 0, 20, 16)).Gap(6).Begin())
        {
            // Who is typing, in this channel.
            using (ui.Row().Key(1).FillWidth().Height(20).Gap(6).AlignItems(Align.Center).Begin())
                if (_chTypingIn == _ch)
                    using (ui.Row().Key(_chTypingWho).Gap(6).AlignItems(Align.Center).Transition(Transition.Fade()).Begin())
                    {
                        for (int d = 0; d < 3; d++)
                            ui.Box().Key(d + 1).Size(5, 5).Radius(3).Fill(t.MutedText).Bounce(1.1f, 0.8f, d * 0.15f).Role(Role.Decoration);
                        ui.Text(ChTyping[_chTypingWho]).Key(9).FontSize(Look.Caption).TextColor(t.MutedText);
                    }
            using (ui.Column().Key(2).FillWidth().Radius(12).Fill(t.Field).Border(1, t.FieldBorder).RingsFocus().Begin())
            {
                if (_chReplyTo >= 0 && ChFind(c, _chReplyTo) is { } quoted)
                    using (ui.Row().Key(1).FillWidth().Gap(8).Padding(new Edges(12, 8, 6, 0)).AlignItems(Align.Center).Transition(Transition.Fade()).Begin())
                    {
                        ui.Icon(Look.Undo).Key(1).Size(14, 14).TextColor(t.AccentText).Role(Role.Decoration);
                        ui.Text(ChReplying[quoted.Who]).Key(2).FontSize(Look.Caption).Bold().TextColor(t.AccentText);
                        ui.Text(quoted.Text).Key(3).FontSize(Look.Caption).TextColor(t.MutedText).Ellipsis().Grow();
                        ChTool(ui, 4, t, Look.Plus, "Cancel reply", new Msg(Act.ChReplyCancel));
                    }
                using (ui.Row().Key(2).FillWidth().Gap(6).Padding(6).AlignItems(Align.End).Begin())
                {
                    ui.TextField(c.Draft, c.Placeholder).Key("chat-box").Grow().MaxHeight(140).Fill(ColorF.Transparent).Border(0, ColorF.Transparent)
                        .Padding(8, 7).Label("Message").OnChange(new Msg(Act.ChDraft)).OnKey(c.Keys, new Msg(Act.ChKey));
                    bool empty = ChBlank(c.Draft);
                    using (ui.Box().Key(2).Size(34, 34).Radius(9).Center().Fill(empty ? t.Track : t.Accent).HoverFill(empty ? t.Track : ColorF.Over(t.Accent, t.Hover))
                        .OnClick(new Msg(Act.ChSend)).Disabled(empty).Role(Role.Button).Label("Send").Tooltip("Send (Enter)").Animate(t.Spring).Begin())
                        ui.Icon(Look.Arrow).Key(1).Size(16, 16).TextColor(empty ? t.MutedText : t.OnAccent).Role(Role.Decoration);
                }
            }
        }
    }

    private static bool ChBlank(TextEditor ed)
    {
        foreach (char ch in ed.Text)
            if (!char.IsWhiteSpace(ch)) return false;
        return true;
    }

    private static ReadOnlySpan<char> ChTime(Span<char> b, double at)
    {
        double s = at - Math.Floor(at / 86400) * 86400;
        int h = (int)(s / 3600), min = (int)(s / 60) % 60;
        return b.TryWrite($"{h:00}:{min:00}", out int n) ? b[..n] : default;
    }

    private static ReadOnlySpan<char> ChDay(Span<char> b, int day)
    {
        if (day == 0) return "Today";
        if (day == -1) return "Yesterday";
        // Today is a Monday, the 16th of November.
        int weekday = ((day % 7) + 7) % 7, date = 16 + day;
        return date >= 1
            ? b.TryWrite($"{ChDays[weekday]} {date} November", out int n) ? b[..n] : default
            : b.TryWrite($"{ChDays[weekday]} {31 + date} October", out int k) ? b[..k] : default;
    }

    private void ChSend(ChChannel c)
    {
        if (ChBlank(c.Draft)) return;
        string text = c.Draft.Text.ToString().Trim();
        ChPost(_ch, ChYou, text, _chReplyTo);
        c.Draft.SetText("");
        _chReplyTo = -1;
        c.NewBelow = 0;
        // What you send is read and answered, typing first.
        if (_chTypingIn < 0 || _chTypingIn == _ch)
        {
            _chTypingIn = _ch;
            _chTypingWho = c.Direct ? c.With : ChPick(c, ChYou);
            if (_chTypingWho == ChYou) _chTypingWho = c.Members[0];
            _chTypingReply = true;
            _chTypingUntil = _chClock + 1.4 + ChRand() * 1.5;
            _chNext = 0;
        }
        // Sending from up the history goes to the end to show it.
        if (!c.Rows.AtEnd) ScrollToRow("chat-list", c.Messages.Count - 1);
    }

    private void UpdateChat(UiContext ctx, Msg msg)
    {
        if (_chs == null) return;
        ChChannel c = _chs[_ch];
        switch (msg.Action)
        {
            case Act.ChOpen:
                if (msg.Id == _ch) break;
                _ch = msg.Id;
                _chReplyTo = -1;
                _chs[_ch].Unread = 0;
                if (_chs[_ch].Rows.AtEnd) _chs[_ch].NewBelow = 0;
                Focus("chat-box");
                break;
            case Act.ChEdges:
                if (c.Rows.AtEnd) c.NewBelow = 0;
                if (c.Rows.NearStart && c.OlderPages > 0 && !c.Loading)
                {
                    c.Loading = true;
                    c.LoadDue = _chClock + 0.6 + ChRand() * 0.5;
                }
                break;
            case Act.ChLatest:
                c.NewBelow = 0;
                ScrollToRow("chat-list", c.Messages.Count - 1);
                break;
            case Act.ChKey:
                if (c.Keys.Is(Keys.Enter) || c.Keys.Is(Keys.KeypadEnter)) ChSend(c);
                else if (c.Keys.Is(Keys.Escape) && _chReplyTo >= 0) _chReplyTo = -1;
                else c.Keys.Handled = false;
                break;
            case Act.ChSend:
                ChSend(c);
                Focus("chat-box");
                break;
            case Act.ChDraft: break;
            case Act.ChHeart or Act.ChCheck:
                if (ChFind(c, msg.Id) is not { } m) break;
                if (msg.Action == Act.ChHeart) m.MyHeart = !m.MyHeart;
                else m.MyCheck = !m.MyCheck;
                break;
            case Act.ChReply:
                _chReplyTo = msg.Id;
                Focus("chat-box");
                break;
            case Act.ChReplyCancel: _chReplyTo = -1; break;
            case Act.ChQuote:
                int at = ChIndex(c, msg.Id);
                if (at < 0) break;
                ScrollToRow("chat-list", at);
                _chFlash = msg.Id;
                _chFlashUntil = _chClock + 1.6;
                break;
        }
    }
}
