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
    private const int ChYou = 0;
    private const int ChAway = 6;          // Kit, the one person who is away
    private const int ChPage = 16;         // messages of history loaded at a time
    private const double ChDaySeconds = 86400;

    private sealed class ChMessage
    {
        public int Id;
        public int Who;
        public int ReplyTo = -1;
        public string Text = "";
        public double At;            // seconds from the start of today; negative for days before
        public int Hearts;           // others' reactions
        public int Checks;
        public bool MyHeart;
        public bool MyCheck;
        public bool Seen;            // one of yours someone has read
    }

    private sealed class ChChannel
    {
        public string Name = "";
        public string Topic = "";
        public string Placeholder = "";
        public bool Direct;
        public int With;             // a direct message: who with
        public int[] Members = [];
        public string MembersTip = "";
        public readonly List<ChMessage> Messages = new(256);
        public readonly ListRows Rows = new(44, 256);
        public readonly TextEditor Draft = new(2000) { Multiline = true, EnterSends = true };
        public readonly KeyState Keys = new();
        public int Unread;
        public int NewBelow;
        public int OlderPages;
        public int Seed;             // which history, live lines and replies are this channel's
        public int Back;             // lines of history read so far
        public int Said;             // live lines said so far
        public int Answered;         // replies used so far
        public bool Loading;
        public double LoadDue;
        public double OldestAt;
    }

    private static readonly string[] ChPeople =
    [
        "You", "Ines Duarte", "Tomasz Wilk", "Amara Obi", "Felix Brandt", "Noor Haddad", "Kit Larsen",
    ];
    private static readonly string[] ChFirst = ["You", "Ines", "Tomasz", "Amara", "Felix", "Noor", "Kit"];
    // Made once, so drawing who is typing, replying or has seen allocates nothing.
    private static readonly string[] ChTyping = Array.ConvertAll(ChFirst, first => first + " is typing…");
    private static readonly string[] ChReplying = Array.ConvertAll(ChFirst, first => "Replying to " + first);
    private static readonly string[] ChSeenBy = Array.ConvertAll(ChFirst, first => "Seen by " + first);
    private static readonly string[] ChInitials = ["YO", "ID", "TW", "AO", "FB", "NH", "KL"];
    private static readonly ColorF[] ChColours =
    [
        ColorF.FromRgb(0x6366F1), ColorF.FromRgb(0xF2506A), ColorF.FromRgb(0x2BB894), ColorF.FromRgb(0xF29A16),
        ColorF.FromRgb(0x4F8CFF), ColorF.FromRgb(0xA855F7), ColorF.FromRgb(0x14A894),
    ];
    private static readonly string[] ChDays =
    [
        "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday",
    ];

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
        [
            "Lunch is here, it's in the kitchen.",
            "Anyone seen the HDMI adapter? The small one.",
            "Fire alarm test in five minutes, don't panic.",
            "Who's in tomorrow? Thinking of booking the big room.",
            "Biscuits in the kitchen, help yourselves.",
        ],
        [
            "Posted the minibus mockup, have a look.",
            "Should the footer use the light or the dark logo?",
            "Tweaked the spacing on the menu headings.",
            "New icon set uploaded, filled ones redrawn.",
            "Does anyone have the brand fonts licence handy?",
        ],
        [
            "Fees page approved by the client.",
            "Lighthouse score is 98 on mobile now.",
            "The booking emails go out from the right address now.",
            "One more redirect found, added it.",
            "Staging updated with the new photos.",
        ],
        [
            "Gerald has a friend now.",
            "It's raining sideways out there.",
            "Someone left cake by the printer.",
            "Quiz night team name ideas?",
        ],
        [
            "Quick one: is the uniform mockup ready?",
            "They asked about a mascot. Your call.",
            "Thanks for this morning.",
        ],
        [
            "The DNS switch is set for 8:45.",
            "Can you check the contact form gets through?",
            "All good on my side.",
        ],
        [
            "Rendering the outro now.",
            "Does the logo sting need sound?",
            "Sent you the 60 fps version.",
        ],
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

    private ChChannel[]? _chChannels;
    private int _chCurrent;              // the open channel
    private int _chNextId = 1;
    private int _chReplyTo = -1;
    private int _chFlash = -1;           // a message lit up for a moment, having been gone to from a reply
    private double _chClock;             // seconds since the start of today
    private double _chStart = double.NaN;
    private double _chNext;
    private double _chLiveAt = 2;        // when someone next starts typing, on the chat clock
    private double _chTypingUntil;
    private double _chFlashUntil;
    private int _chTypingWho;
    private int _chTypingIn = -1;
    private bool _chTypingReply;
    private uint _chRng = 0x9E3779B9;

    // A number from 0 up to 1: xorshift32, the same sequence every run, so the page draws the same each time.
    private float ChRand()
    {
        uint state = _chRng;
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        _chRng = state;
        return state / 4294967296f; // 2^32
    }

    private static ChChannel ChMake(string name, string topic, int seed, int[] members)
    {
        return new ChChannel
        {
            Name = name,
            Topic = topic,
            Seed = seed,
            Members = members,
            Placeholder = "Message #" + name,
            MembersTip = $"{members.Length + 1} members",
        };
    }

    private static ChChannel ChMakeDirect(string name, int who, int seed, string placeholder)
    {
        return new ChChannel
        {
            Name = name,
            Direct = true,
            With = who,
            Seed = seed,
            Members = [who],
            Placeholder = placeholder,
        };
    }

    private void ChInit()
    {
        _chChannels =
        [
            ChMake("general", "Studio news, lunch, and the plant delivery", 0, [1, 2, 3, 4, 5, 6]),
            ChMake("design", "Work in progress: post early, post often", 1, [1, 2, 3, 4, 6]),
            ChMake("launch", "Bluewater Dental site: go-live Tuesday 9:00", 2, [2, 4, 5]),
            ChMake("random", "Gerald the seagull and other news", 3, [1, 2, 3, 4, 5, 6]),
            ChMakeDirect("Ines Duarte", 1, 4, "Message Ines"),
            ChMakeDirect("Felix Brandt", 4, 5, "Message Felix"),
            ChMakeDirect("Kit Larsen", 6, 6, "Message Kit"),
        ];
        _chCurrent = 1;
        const double HalfPastNine = 9.5 * 3600; // this morning, where the latest of each history is
        foreach (ChChannel channel in _chChannels)
        {
            channel.OldestAt = HalfPastNine;
            ChOlder(channel, ChPage);
            channel.Rows.Reset(channel.Messages.Count);
        }
        _chChannels[0].Unread = 3;
        _chChannels[3].Unread = 1;
        _chChannels[5].Unread = 2;
    }

    // Up to count older messages above the oldest one, walking back through the channel's history: through the
    // day, and into the days before.
    private void ChOlder(ChChannel channel, int count)
    {
        string[] lines = ChLines[channel.Seed];
        count = Math.Min(count, lines.Length - channel.Back);
        var older = new ChMessage[count];
        double at = channel.OldestAt;
        for (int k = count - 1; k >= 0; k--)
        {
            // Runs of a few messages minutes apart; now and then an hour or two, or the evening before.
            float roll = ChRand();
            float secondsBefore = roll switch
            {
                < 0.55f => 40 + ChRand() * 200,         // the same conversation: under five minutes
                < 0.9f => 900 + ChRand() * 4000,        // later on: a quarter of an hour to an hour and a half
                _ => 9 * 3600 + ChRand() * 9000,        // the evening before: nine to eleven and a half hours
            };
            at -= secondsBefore;
            string line = lines[lines.Length - 1 - channel.Back++];
            // About one in eight has hearts from up to three others, one in twelve a tick.
            int hearts = 0;
            if (ChRand() < 0.12f)
                hearts = 1 + (int)(ChRand() * Math.Min(3, channel.Members.Length));
            int checks = ChRand() < 0.08f ? 1 : 0;
            older[k] = new ChMessage
            {
                Id = _chNextId++,
                Who = line[0] - '0',
                Text = line[2..],
                At = at,
                Seen = true,
                Hearts = hearts,
                Checks = checks,
            };
        }
        channel.OldestAt = at;
        // Pages of history left, the last one perhaps short.
        channel.OlderPages = (lines.Length - channel.Back + ChPage - 1) / ChPage;
        channel.Messages.InsertRange(0, older);
    }

    // Someone in the channel other than the last to speak (now and then, you).
    private int ChPick(ChChannel channel, int lastWho)
    {
        for (int tries = 0; tries < 8; tries++)
        {
            int who = ChRand() < 0.15f ? ChYou : channel.Members[(int)(ChRand() * channel.Members.Length)];
            if (who != lastWho)
                return who;
        }
        return channel.Members[0];
    }

    private double ChatNextTick() => _chChannels == null || _page != Page.Chat ? double.PositiveInfinity : _chNext;

    private void ChatTick(double now)
    {
        if (_chChannels == null || _page != Page.Chat || now < _chNext)
            return;
        if (double.IsNaN(_chStart))
        {
            const double QuarterPastTwo = 14.25 * 3600; // in the afternoon, when the page opens
            _chStart = now - QuarterPastTwo;
            _chLiveAt = QuarterPastTwo + 2;
        }
        _chClock = now - _chStart;
        _chNext = now + 0.25;

        foreach (ChChannel channel in _chChannels)
        {
            if (channel.Loading && _chClock >= channel.LoadDue)
            {
                // History arrives: above what is being read, which stays put.
                int before = channel.Messages.Count;
                ChOlder(channel, ChPage);
                channel.Loading = false;
                channel.Rows.Insert(0, channel.Messages.Count - before);
            }
        }

        if (_chTypingIn >= 0 && _chClock >= _chTypingUntil)
        {
            ChChannel channel = _chChannels[_chTypingIn];
            string[] say = _chTypingReply ? ChReplies[channel.Seed] : ChLive[channel.Seed];
            // In turn, so none comes twice running.
            int turn = _chTypingReply ? channel.Answered++ : channel.Said++;
            ChPost(_chTypingIn, _chTypingWho, say[turn % say.Length]);
            // Whoever answered has read what you sent.
            if (_chTypingReply)
            {
                for (int i = channel.Messages.Count - 2; i >= 0 && channel.Messages[i].Who == ChYou; i--)
                    channel.Messages[i].Seen = true;
            }
            _chTypingIn = -1;
            _chLiveAt = _chClock + 4 + ChRand() * 6;
        }
        else if (_chTypingIn < 0 && _chClock >= _chLiveAt)
        {
            // Someone starts typing somewhere: here more often than elsewhere.
            int index = ChRand() < 0.55f ? _chCurrent : (int)(ChRand() * _chChannels.Length);
            ChChannel channel = _chChannels[index];
            _chTypingIn = index;
            int lastWho = channel.Messages.Count > 0 ? channel.Messages[^1].Who : -1;
            _chTypingWho = channel.Direct ? channel.With : ChPick(channel, lastWho);
            if (_chTypingWho == ChYou)
                _chTypingWho = channel.Members[0];
            _chTypingReply = false;
            _chTypingUntil = _chClock + 1.6 + ChRand() * 2;
        }
        if (_chFlash >= 0 && _chClock >= _chFlashUntil)
            _chFlash = -1;
    }

    private void ChPost(int channelIndex, int who, string text, int replyTo = -1)
    {
        ChChannel channel = _chChannels![channelIndex];
        channel.Messages.Add(new ChMessage
        {
            Id = _chNextId++,
            Who = who,
            Text = text,
            At = _chClock,
            ReplyTo = replyTo,
        });
        channel.Rows.Add();
        if (who == ChYou)
            return;
        if (channelIndex != _chCurrent)
            channel.Unread++;
        else if (!channel.Rows.AtEnd)
            channel.NewBelow++;
    }

    private ChMessage? ChFind(ChChannel channel, int id)
    {
        foreach (ChMessage message in channel.Messages)
        {
            if (message.Id == id)
                return message;
        }
        return null;
    }

    private int ChIndex(ChChannel channel, int id)
    {
        for (int i = 0; i < channel.Messages.Count; i++)
        {
            if (channel.Messages[i].Id == id)
                return i;
        }
        return -1;
    }

    private void ChatPage(Ui<Msg> ui)
    {
        if (_chChannels == null)
            ChInit();
        Theme t = ui.Theme;
        Header(ui, "SHOWCASE", "Chat",
            "The team chat of a small design studio. Scroll up and older messages load above without moving what " +
            "you're reading. People talk while you watch; channels you're not in count what you missed. Enter " +
            "sends, Shift+Enter starts a new line; hover a message to react or reply.");
        ColorF shadow = new(0, 0, 0, t.IsDark ? 0.25f : 0.04f);
        using (ui.Row().Key(2)
            .FillWidth().Height(680)
            .Radius(Look.CardRadius).Fill(t.Surface).Border(1, t.Border).Clip().Shadow(0, 1, 2, shadow)
            .Begin())
        {
            ChSidebar(ui, 1, t);
            ui.Box().Key(2).Width(1).FillHeight().Fill(t.Border).Role(Role.Decoration);
            ChConversation(ui, 3, t);
        }
    }

    private void ChSidebar(Ui<Msg> ui, int key, Theme t)
    {
        using (ui.Column().Key(key).Role(Role.Group).Label("Conversations")
            .Width(248).FillHeight().Padding(new Edges(12, 16, 12, 12)).Gap(2)
            .Fill(t.Background.WithAlpha(0.5f))
            .Begin())
        {
            using (ui.Row().Key(1).FillWidth().Gap(10).AlignItems(Align.Center).Padding(new Edges(6, 0, 6, 12)).Begin())
            {
                ColorF logoFrom = ColorF.FromRgb(0x14A894).ReadableOn(ColorF.White);
                ColorF logoTo = ColorF.FromRgb(0x4F8CFF).ReadableOn(ColorF.White);
                using (ui.Box().Key(1).Role(Role.Decoration)
                    .Size(30, 30).Center()
                    .Radius(9).LinearGradient(logoFrom, logoTo, 135)
                    .Begin())
                    ui.Text("L").Key(1).Bold().TextColor(ColorF.White);
                using (ui.Column().Key(2).Gap(1).Begin())
                {
                    ui.Text("Lanternfish Studio").Key(1).Bold();
                    ui.Text("7 people").Key(2).FontSize(Look.Caption).TextColor(t.MutedText);
                }
            }
            ui.Text("CHANNELS").Key(2)
                .Padding(new Edges(8, 8, 8, 4))
                .FontSize(Look.Caption - 1).Bold().TextColor(t.MutedText);
            for (int i = 0; i < 4; i++)
                ChEntry(ui, 10 + i, t, i);
            ui.Text("DIRECT MESSAGES").Key(3)
                .Padding(new Edges(8, 16, 8, 4))
                .FontSize(Look.Caption - 1).Bold().TextColor(t.MutedText);
            for (int i = 4; i < _chChannels!.Length; i++)
                ChEntry(ui, 10 + i, t, i);
        }
    }

    private void ChEntry(Ui<Msg> ui, int key, Theme t, int i)
    {
        ChChannel channel = _chChannels![i];
        bool open = i == _chCurrent;
        bool unread = channel.Unread > 0;
        ColorF fill = open ? t.Selection : ColorF.Transparent;
        ColorF hover = open ? t.Selection : t.Hover;
        ColorF ink = unread || open ? t.Text : t.MutedText;
        using (ui.Row().Key(key).Role(Role.Tab).Selected(open).Label(channel.Name)
            .FillWidth().Height(34).Gap(10).Padding(8, 0).AlignItems(Align.Center)
            .Radius(8).Fill(fill).HoverFill(hover).PressedFill(t.Pressed)
            .OnClick(new Msg(Act.ChOpen, i))
            .Begin())
        {
            if (channel.Direct)
            {
                using (ui.Box().Key(1).Size(22, 22).Role(Role.Decoration).Begin())
                {
                    ChFace(ui, 1, channel.With, 22);
                    ColorF status = channel.With == ChAway ? t.Warning : t.Success;
                    ui.Box().Key(2).Absolute(15, 15).Size(9, 9).Radius(5).Fill(status).Border(2, t.Surface);
                }
            }
            else
            {
                ui.Icon(Look.Hash).Key(1).Size(16, 16).TextColor(ink).Role(Role.Decoration);
            }
            ui.Text(channel.Name).Key(2).Grow().Ellipsis().Bold(unread).TextColor(ink);
            if (unread)
            {
                ui.Text($"{channel.Unread}").Key(3).Label("unread")
                    .Padding(7, 1)
                    .Radius(9).Fill(t.Accent).TextColor(t.OnAccent).FontSize(Look.Caption).Bold()
                    .Transition(Transition.Zoom());
            }
        }
    }

    private static Element<Msg> ChFace(Ui<Msg> ui, int key, int who, float size)
    {
        Element<Msg> face = ui.Box().Key(key).Role(Role.Decoration)
            .Size(size, size).Center()
            .Radius(size / 2).Fill(ChColours[who].ReadableOn(ColorF.White));
        using (face.Begin())
            ui.Text(ChInitials[who]).Key(1).FontSize(size * 0.36f).Bold().TextColor(ColorF.White);
        return face;
    }

    private void ChConversation(Ui<Msg> ui, int key, Theme t)
    {
        ChChannel channel = _chChannels![_chCurrent];
        using (ui.Column().Key(key).Share().FillHeight().Begin())
        {
            ChTitle(ui, 1, t, channel);
            ui.Box().Key(2).FillWidth().Height(1).Fill(t.Border).Role(Role.Decoration);

            // The messages, and over them the history loading at the top and the way back to the latest at the
            // bottom.
            using (ui.Column().Key(3).FillWidth().Grow().Begin())
            {
                using (ChildScope<Msg> rows = ui.Column().Key("chat-list").Role(Role.List).Label("Messages")
                    .FillWidth().Grow().Padding(new Edges(0, 12, 0, 8))
                    .Scrollbars().Virtualize(channel.Rows, new Msg(Act.ChEdges)).StickToEnd()
                    .Begin())
                {
                    for (int i = rows.First; i < rows.End; i++)
                        ChRow(ui, t, channel, i);
                }
                if (channel.Loading)
                {
                    ColorF shadow = new(0, 0, 0, 0.12f);
                    using (ui.Row().Key(2)
                        .Pin(Align.Center, Align.Start, 0, 12).Gap(8).Padding(12, 6).AlignItems(Align.Center)
                        .Radius(16).Fill(t.Surface).Border(1, t.Border).Shadow(0, 2, 8, shadow)
                        .Transition(Transition.Fade())
                        .Begin())
                    {
                        ui.Spinner().Key(1).Size(14, 14).Label("Loading");
                        ui.Text("Loading earlier messages").Key(2).FontSize(Look.Small).TextColor(t.MutedText);
                    }
                }
                if (!channel.Rows.AtEnd)
                    ChJumpToLatest(ui, 3, t, channel);
            }

            ChComposer(ui, 4, t, channel);
        }
    }

    // Who and what this is.
    private static void ChTitle(Ui<Msg> ui, int key, Theme t, ChChannel channel)
    {
        using (ui.Row().Key(key).FillWidth().Height(60).Padding(20, 0).Gap(12).AlignItems(Align.Center).Begin())
        {
            if (channel.Direct)
                ChFace(ui, 1, channel.With, 30);
            else
                ui.Icon(Look.Hash).Key(1).Size(20, 20).TextColor(t.MutedText).Role(Role.Decoration);
            using (ui.Column().Key(2).Grow().Gap(2).Begin())
            {
                ui.Text(channel.Name).Key(1).FontSize(Look.Lead).Bold();
                if (channel.Direct)
                {
                    string presence = channel.With == ChAway ? "Away · back at four" : "Active now";
                    ui.Text(presence).Key(2).FontSize(Look.Caption).TextColor(t.MutedText);
                }
                else
                {
                    ui.Text(channel.Topic).Key(2).FontSize(Look.Caption).TextColor(t.MutedText).Ellipsis();
                }
            }
            if (!channel.Direct)
            {
                // Up to four faces, each 26 px and overlapping the last by 8.
                int faces = Math.Min(4, channel.Members.Length);
                int stackWidth = 26 + 18 * (faces - 1);
                using (ui.Box().Key(3).Size(stackWidth, 26).Tooltip(channel.MembersTip).Begin())
                {
                    for (int i = 0; i < faces; i++)
                        ChFace(ui, i + 1, channel.Members[i], 26).Absolute(18 * i, 0).Border(2, t.Surface);
                }
            }
        }
    }

    // Shown when scrolled up from the latest: a way back down, counting what came in meanwhile.
    private static void ChJumpToLatest(Ui<Msg> ui, int key, Theme t, ChChannel channel)
    {
        bool hasNew = channel.NewBelow > 0;
        ColorF fill = hasNew ? t.Accent : t.Surface;
        ColorF border = hasNew ? t.Accent : t.Border;
        ColorF hover = hasNew ? ColorF.Over(t.Accent, t.Hover) : t.Hover;
        ColorF ink = hasNew ? t.OnAccent : t.Text;
        ColorF shadow = new(0, 0, 0, 0.16f);
        using (ui.Row().Key(key).Role(Role.Button).Label("Jump to latest")
            .Pin(Align.Center, Align.End, 0, -14).Gap(8).Padding(14, 8).AlignItems(Align.Center)
            .Radius(18).Fill(fill).Border(1, border).HoverFill(hover).Shadow(0, 2, 10, shadow)
            .OnClick(new Msg(Act.ChLatest)).Transition(Transition.Slide(TransitionEdge.Bottom))
            .Begin())
        {
            ui.Icon(Look.Arrow).Key(1).Size(14, 14).Rotate(90).TextColor(ink).Role(Role.Decoration);
            if (hasNew)
            {
                ui.Text($"{channel.NewBelow} new {(channel.NewBelow == 1 ? "message" : "messages")}").Key(2)
                    .FontSize(Look.Small).Bold().TextColor(ink);
            }
            else
            {
                ui.Text("Jump to latest").Key(2).FontSize(Look.Small).Bold().TextColor(ink);
            }
        }
    }

    // A message: the day it starts if it's the first that day, then who and when unless it follows on from the
    // same person.
    private void ChRow(Ui<Msg> ui, Theme t, ChChannel channel, int i)
    {
        ChMessage message = channel.Messages[i];
        ChMessage? previous = i > 0 ? channel.Messages[i - 1] : null;
        int day = (int)Math.Floor(message.At / ChDaySeconds);
        bool newDay = previous == null || (int)Math.Floor(previous.At / ChDaySeconds) != day;
        // Within five minutes of the same person's last, and not a reply: no face or name again.
        bool follows = !newDay && previous!.Who == message.Who && message.At - previous.At < 300 && message.ReplyTo < 0;
        Span<char> buffer = stackalloc char[40];
        using (ui.Column().Key(message.Id).FillWidth().Begin())
        {
            if (i == 0 && channel.OlderPages == 0)
                ChStart(ui, t, channel);
            if (newDay)
            {
                using (ui.Row().Key(1).Role(Role.Decoration)
                    .FillWidth().Padding(20, 14).Gap(12).AlignItems(Align.Center)
                    .Begin())
                {
                    ui.Box().Key(1).Grow().Height(1).Fill(t.Border);
                    ui.Text(ChDay(buffer, day)).Key(2).FontSize(Look.Caption).Bold().TextColor(t.MutedText);
                    ui.Box().Key(3).Grow().Height(1).Fill(t.Border);
                }
            }
            bool lit = message.Id == _chFlash;
            ColorF flash = t.Accent.WithAlpha(0.14f);
            ColorF fill = lit ? flash : ColorF.Transparent;
            ColorF hover = lit ? flash : t.Hover;
            float top = follows ? 2 : 8;
            using (ui.Row().Key(2).Role(Role.ListItem).Label(message.Text)
                .FillWidth().Padding(new Edges(20, top, 20, 2)).Gap(12).AlignItems(Align.Start)
                .Fill(fill).HoverFill(hover)
                .Animate(t.Spring)
                .Begin())
            {
                if (follows)
                {
                    ui.Text(ChTime(buffer, message.At)).Key(1)
                        .Width(36).Padding(new Edges(0, 2, 0, 0))
                        .FontSize(Look.Caption - 1).TextColor(t.MutedText).TextAlign(TextAlign.End)
                        .ShowOnHover();
                }
                else
                {
                    ChFace(ui, 1, message.Who, 36);
                }
                ChBody(ui, 2, t, channel, i, follows, buffer);
                // On hover: react or reply.
                ColorF shadow = new(0, 0, 0, 0.1f);
                using (ui.Row().Key(3)
                    .Gap(2).Padding(2)
                    .Radius(8).Fill(t.Surface).Border(1, t.Border).Shadow(0, 1, 4, shadow)
                    .ShowOnHover()
                    .Begin())
                {
                    ChTool(ui, 1, t, Look.Heart, "Love", new Msg(Act.ChHeart, message.Id));
                    ChTool(ui, 2, t, Look.Check, "Done", new Msg(Act.ChCheck, message.Id));
                    ChTool(ui, 3, t, Look.Undo, "Reply", new Msg(Act.ChReply, message.Id));
                }
            }
        }
    }

    // Who and when (unless it follows on), what it replies to, what it says, its reactions, and whether yours was
    // seen.
    private void ChBody(Ui<Msg> ui, int key, Theme t, ChChannel channel, int i, bool follows, Span<char> buffer)
    {
        ChMessage message = channel.Messages[i];
        using (ui.Column().Key(key).Grow().Gap(3).Begin())
        {
            if (!follows)
            {
                using (ui.Row().Key(1).Gap(8).AlignItems(Align.End).Begin())
                {
                    ui.Text(ChPeople[message.Who]).Key(1).Bold();
                    ui.Text(ChTime(buffer, message.At)).Key(2).FontSize(Look.Caption).TextColor(t.MutedText);
                }
            }
            if (message.ReplyTo >= 0 && ChFind(channel, message.ReplyTo) is { } quoted)
            {
                using (ui.Row().Key(2).Role(Role.Link).Label("Go to the message replied to")
                    .Gap(8).Padding(10, 6).MaxWidth(520)
                    .Radius(8).Fill(t.Track).HoverFill(t.Hover)
                    .OnClick(new Msg(Act.ChQuote, message.ReplyTo))
                    .Begin())
                {
                    ui.Box().Key(1).Width(3).Height(32).Radius(2).Fill(ChColours[quoted.Who]).Role(Role.Decoration);
                    using (ui.Column().Key(2).Grow().Gap(1).Begin())
                    {
                        ui.Text(ChPeople[quoted.Who]).Key(1).FontSize(Look.Caption).Bold();
                        ui.Text(quoted.Text).Key(2).FontSize(Look.Small).TextColor(t.MutedText).Ellipsis();
                    }
                }
            }
            ui.Text(message.Text).Key(3).Wrap().LineHeight(1.4f).MaxWidth(620).Selectable();
            int hearts = message.Hearts + (message.MyHeart ? 1 : 0);
            int checks = message.Checks + (message.MyCheck ? 1 : 0);
            if (hearts + checks > 0)
            {
                using (ui.Row().Key(4).Gap(6).Padding(new Edges(0, 2, 0, 0)).Begin())
                {
                    if (hearts > 0)
                        ChReaction(ui, 1, t, Look.Heart, hearts, message.MyHeart, new Msg(Act.ChHeart, message.Id));
                    if (checks > 0)
                        ChReaction(ui, 2, t, Look.Check, checks, message.MyCheck, new Msg(Act.ChCheck, message.Id));
                }
            }
            if (message.Who == ChYou && i == channel.Messages.Count - 1)
            {
                string status;
                if (!message.Seen)
                    status = "Sent";
                else if (channel.Direct)
                    status = ChSeenBy[channel.With];
                else
                    status = "Seen";
                ui.Text(status).Key(5).FontSize(Look.Caption).TextColor(t.MutedText);
            }
        }
    }

    private static void ChStart(Ui<Msg> ui, Theme t, ChChannel channel)
    {
        using (ui.Column().Key(9).FillWidth().Padding(new Edges(20, 20, 20, 10)).Gap(6).Begin())
        {
            if (channel.Direct)
            {
                ChFace(ui, 1, channel.With, 52);
            }
            else
            {
                using (ui.Box().Key(1).Size(52, 52).Radius(14).Fill(t.Track).Center().Role(Role.Decoration).Begin())
                    ui.Icon(Look.Hash).Key(1).Size(26, 26).TextColor(t.MutedText);
            }
            // Each its own ui.Text($"…"): an interpolation inside a ?: is made into a string first, every render.
            Element<Msg> title, about;
            if (channel.Direct)
            {
                title = ui.Text(channel.Name);
                about = ui.Text($"This is the start of your messages with {channel.Name}.");
            }
            else
            {
                title = ui.Text($"Welcome to #{channel.Name}");
                about = ui.Text($"This is the start of #{channel.Name}. {channel.Topic}.");
            }
            title.Key(2).FontSize(Look.Heading + 4).Bold();
            about.Key(3).TextColor(t.MutedText).Wrap();
        }
    }

    private static void ChReaction(
        Ui<Msg> ui, int key, Theme t, GpuCs.Imaging.VectorPath icon, int count, bool mine, Msg click)
    {
        ColorF tint = t.Accent.WithAlpha(0.14f);
        ColorF fill = mine ? tint : t.Track;
        ColorF border = mine ? t.Accent : ColorF.Transparent;
        ColorF hover = mine ? t.Accent.WithAlpha(0.22f) : t.Hover;
        ColorF ink = mine ? t.Readable(t.Accent, tint) : t.Readable(t.MutedText, t.Track);
        string name = icon == Look.Heart ? "Love" : "Done";
        using (ui.Row().Key(key).Role(Role.Button).Selected(mine).Label(name)
            .Gap(5).Padding(8, 3).AlignItems(Align.Center)
            .Radius(12).Fill(fill).Border(1, border).HoverFill(hover)
            .OnClick(click).Transition(Transition.Zoom())
            .Begin())
        {
            ui.Icon(icon).Key(1).Size(12, 12).TextColor(ink).Role(Role.Decoration);
            ui.Text($"{count}").Key(2).FontSize(Look.Caption).Bold().TextColor(ink);
        }
    }

    private static void ChTool(Ui<Msg> ui, int key, Theme t, GpuCs.Imaging.VectorPath icon, string tip, Msg click)
    {
        using (ui.Box().Key(key).Role(Role.Button).Label(tip)
            .Size(28, 28).Center()
            .Radius(6).HoverFill(t.Hover).PressedFill(t.Pressed)
            .OnClick(click).Tooltip(tip)
            .Begin())
            ui.Icon(icon).Key(1).Size(15, 15).TextColor(t.MutedText).Role(Role.Decoration);
    }

    private void ChComposer(Ui<Msg> ui, int key, Theme t, ChChannel channel)
    {
        using (ui.Column().Key(key).FillWidth().Padding(new Edges(20, 0, 20, 16)).Gap(6).Begin())
        {
            // Who is typing, in this channel.
            using (ui.Row().Key(1).FillWidth().Height(20).Gap(6).AlignItems(Align.Center).Begin())
            {
                if (_chTypingIn == _chCurrent)
                {
                    using (ui.Row().Key(_chTypingWho)
                        .Gap(6).AlignItems(Align.Center)
                        .Transition(Transition.Fade())
                        .Begin())
                    {
                        // Three dots bouncing one after another.
                        for (int dot = 0; dot < 3; dot++)
                        {
                            ui.Box().Key(dot + 1).Role(Role.Decoration)
                                .Size(5, 5)
                                .Radius(3).Fill(t.MutedText)
                                .Bounce(1.1f, 0.8f, dot * 0.15f);
                        }
                        ui.Text(ChTyping[_chTypingWho]).Key(9).FontSize(Look.Caption).TextColor(t.MutedText);
                    }
                }
            }
            using (ui.Column().Key(2)
                .FillWidth()
                .Radius(12).Fill(t.Field).Border(1, t.FieldBorder).RingsFocus()
                .Begin())
            {
                if (_chReplyTo >= 0 && ChFind(channel, _chReplyTo) is { } quoted)
                {
                    using (ui.Row().Key(1)
                        .FillWidth().Gap(8).Padding(new Edges(12, 8, 6, 0)).AlignItems(Align.Center)
                        .Transition(Transition.Fade())
                        .Begin())
                    {
                        ui.Icon(Look.Undo).Key(1).Size(14, 14).TextColor(t.AccentText).Role(Role.Decoration);
                        ui.Text(ChReplying[quoted.Who]).Key(2).FontSize(Look.Caption).Bold().TextColor(t.AccentText);
                        ui.Text(quoted.Text).Key(3).FontSize(Look.Caption).TextColor(t.MutedText).Ellipsis().Grow();
                        ChTool(ui, 4, t, Look.Plus, "Cancel reply", new Msg(Act.ChReplyCancel));
                    }
                }
                using (ui.Row().Key(2).FillWidth().Gap(6).Padding(6).AlignItems(Align.End).Begin())
                {
                    ui.TextField(channel.Draft, channel.Placeholder).Key("chat-box").Label("Message")
                        .Grow().MaxHeight(140).Padding(8, 7)
                        .Fill(ColorF.Transparent).Border(0, ColorF.Transparent)
                        .OnChange(new Msg(Act.ChDraft)).OnKey(channel.Keys, new Msg(Act.ChKey));
                    bool empty = ChBlank(channel.Draft);
                    ColorF fill = empty ? t.Track : t.Accent;
                    ColorF hover = empty ? t.Track : ColorF.Over(t.Accent, t.Hover);
                    ColorF ink = empty ? t.MutedText : t.OnAccent;
                    using (ui.Box().Key(2).Role(Role.Button).Label("Send").Disabled(empty)
                        .Size(34, 34).Center()
                        .Radius(9).Fill(fill).HoverFill(hover)
                        .OnClick(new Msg(Act.ChSend)).Tooltip("Send (Enter)").Animate(t.Spring)
                        .Begin())
                        ui.Icon(Look.Arrow).Key(1).Size(16, 16).TextColor(ink).Role(Role.Decoration);
                }
            }
        }
    }

    private static bool ChBlank(TextEditor editor)
    {
        foreach (char character in editor.Text)
        {
            if (!char.IsWhiteSpace(character))
                return false;
        }
        return true;
    }

    private static ReadOnlySpan<char> ChTime(Span<char> buffer, double at)
    {
        double secondsIntoDay = at - Math.Floor(at / ChDaySeconds) * ChDaySeconds;
        int hours = (int)(secondsIntoDay / 3600);
        int minutes = (int)(secondsIntoDay / 60) % 60;
        return buffer.TryWrite($"{hours:00}:{minutes:00}", out int length) ? buffer[..length] : default;
    }

    private static ReadOnlySpan<char> ChDay(Span<char> buffer, int day)
    {
        if (day == 0)
            return "Today";
        if (day == -1)
            return "Yesterday";
        // Today is a Monday, the 16th of November. A day before today is negative, and so is its remainder.
        int weekday = ((day % 7) + 7) % 7;
        int date = 16 + day;
        bool written;
        int length;
        if (date >= 1)
            written = buffer.TryWrite($"{ChDays[weekday]} {date} November", out length);
        else
            written = buffer.TryWrite($"{ChDays[weekday]} {31 + date} October", out length);
        return written ? buffer[..length] : default;
    }

    private void ChSend(ChChannel channel)
    {
        if (ChBlank(channel.Draft))
            return;
        string text = channel.Draft.Text.ToString().Trim();
        ChPost(_chCurrent, ChYou, text, _chReplyTo);
        channel.Draft.SetText("");
        _chReplyTo = -1;
        channel.NewBelow = 0;
        // What you send is read and answered, typing first.
        if (_chTypingIn < 0 || _chTypingIn == _chCurrent)
        {
            _chTypingIn = _chCurrent;
            _chTypingWho = channel.Direct ? channel.With : ChPick(channel, ChYou);
            if (_chTypingWho == ChYou)
                _chTypingWho = channel.Members[0];
            _chTypingReply = true;
            _chTypingUntil = _chClock + 1.4 + ChRand() * 1.5;
            _chNext = 0;
        }
        // Sending from up the history goes to the end to show it.
        if (!channel.Rows.AtEnd)
            ScrollToRow("chat-list", channel.Messages.Count - 1);
    }

    private void UpdateChat(UiContext ctx, Msg msg)
    {
        if (_chChannels == null)
            return;
        ChChannel channel = _chChannels[_chCurrent];
        switch (msg.Action)
        {
            case Act.ChOpen:
                if (msg.Id == _chCurrent)
                    break;
                _chCurrent = msg.Id;
                _chReplyTo = -1;
                _chChannels[_chCurrent].Unread = 0;
                if (_chChannels[_chCurrent].Rows.AtEnd)
                    _chChannels[_chCurrent].NewBelow = 0;
                Focus("chat-box");
                break;
            case Act.ChEdges:
                if (channel.Rows.AtEnd)
                    channel.NewBelow = 0;
                if (channel.Rows.NearStart && channel.OlderPages > 0 && !channel.Loading)
                {
                    channel.Loading = true;
                    channel.LoadDue = _chClock + 0.6 + ChRand() * 0.5;
                }
                break;
            case Act.ChLatest:
                channel.NewBelow = 0;
                ScrollToRow("chat-list", channel.Messages.Count - 1);
                break;
            case Act.ChKey:
                if (channel.Keys.Is(Keys.Enter) || channel.Keys.Is(Keys.KeypadEnter))
                    ChSend(channel);
                else if (channel.Keys.Is(Keys.Escape) && _chReplyTo >= 0)
                    _chReplyTo = -1;
                else
                    channel.Keys.Handled = false;
                break;
            case Act.ChSend:
                ChSend(channel);
                Focus("chat-box");
                break;
            case Act.ChDraft:
                break;
            case Act.ChHeart or Act.ChCheck:
                if (ChFind(channel, msg.Id) is not { } message)
                    break;
                if (msg.Action == Act.ChHeart)
                    message.MyHeart = !message.MyHeart;
                else
                    message.MyCheck = !message.MyCheck;
                break;
            case Act.ChReply:
                _chReplyTo = msg.Id;
                Focus("chat-box");
                break;
            case Act.ChReplyCancel:
                _chReplyTo = -1;
                break;
            case Act.ChQuote:
                int index = ChIndex(channel, msg.Id);
                if (index < 0)
                    break;
                ScrollToRow("chat-list", index);
                _chFlash = msg.Id;
                _chFlashUntil = _chClock + 1.6;
                break;
        }
    }
}
