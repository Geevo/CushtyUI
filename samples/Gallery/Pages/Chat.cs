// Chat: the team chat of Lanternfish Studio, a made-up design studio. Four channels and three people to talk to, each
// with history going back days: scroll up and older messages load above without moving what you're reading. The team
// talks while you watch, typing first; a channel you aren't in counts what you've missed, and one you've scrolled up in
// offers a way back to the latest. Send with Enter (Shift+Enter for a new line), reply to a message, react to one.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;
using static Parts;

public sealed partial class GalleryApp
{
    private const int ChatYou = 0;
    private const int ChatAway = 6;          // Kit, the one person who is away
    private const int ChatHistoryBatch = 16;         // messages of history loaded at a time
    private const double ChatDaySeconds = 86400;

    private sealed class ChatMessage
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

    private sealed class ChatChannel
    {
        public string Name = "";
        public string Topic = "";
        public string Placeholder = "";
        public bool Direct;
        public int With;             // a direct message: who with
        public int[] Members = [];
        public string MembersTip = "";
        public readonly List<ChatMessage> Messages = new(256);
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

    private static readonly string[] ChatPeople =
    [
        "You", "Ines Duarte", "Tomasz Wilk", "Amara Obi", "Felix Brandt", "Noor Haddad", "Kit Larsen",
    ];
    private static readonly string[] ChatFirst = ["You", "Ines", "Tomasz", "Amara", "Felix", "Noor", "Kit"];
    // Made once, so drawing who is typing, replying or has seen allocates nothing.
    private static readonly string[] ChatTyping = Array.ConvertAll(ChatFirst, first => first + " is typing…");
    private static readonly string[] ChatReplying = Array.ConvertAll(ChatFirst, first => "Replying to " + first);
    private static readonly string[] ChatSeenBy = Array.ConvertAll(ChatFirst, first => "Seen by " + first);
    private static readonly string[] ChatInitials = ["YO", "ID", "TW", "AO", "FB", "NH", "KL"];
    private static readonly ColorF[] ChatColours =
    [
        ColorF.FromRgb(0x6366F1), ColorF.FromRgb(0xF2506A), ColorF.FromRgb(0x2BB894), ColorF.FromRgb(0xF29A16),
        ColorF.FromRgb(0x4F8CFF), ColorF.FromRgb(0xA855F7), ColorF.FromRgb(0x14A894),
    ];
    private static readonly string[] ChatDays =
    [
        "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday",
    ];

    // Each channel's history, oldest first: who said it (an index into ChatPeople), a bar, then what they said.
    // It's read back a page at a time as you scroll up, and runs out at the start of the channel.
    private static readonly string[][] ChatLines =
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
    private static readonly string[][] ChatLive =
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
    private static readonly string[][] ChatReplies =
    [
        ["Sounds good!", "Ha, fair.", "Noted, thanks.", "Good to know."],
        ["Nice, I like that.", "Let's try it and see.", "Agreed, go for it.", "Hmm, can you post a screenshot?"],
        ["On it.", "Thanks, adding it to the doc.", "Good catch.", "Will check after lunch."],
        ["Ha!", "Same.", "Honestly, yes.", "Gerald approves."],
        ["Perfect, thank you.", "Great, I'll let them know.", "Sounds good."],
        ["Brilliant.", "Thanks, all sorted then.", "Will do."],
        ["Love it.", "Trying that now.", "Good shout."],
    ];

    private ChatChannel[]? _chatChannels;
    private int _chatCurrent;              // the open channel
    private int _chatNextId = 1;
    private int _chatReplyTo = -1;
    private int _chatFlash = -1;           // a message lit up for a moment, having been gone to from a reply
    private double _chatClock;             // seconds since the start of today
    private double _chatStart = double.NaN;
    private double _chatNext;
    private double _chatLiveAt = 2;        // when someone next starts typing, on the chat clock
    private double _chatTypingUntil;
    private double _chatFlashUntil;
    private int _chatTypingWho;
    private int _chatTypingIn = -1;
    private bool _chatTypingReply;
    private uint _chatRng = 0x9E3779B9;

    // A number from 0 up to 1: xorshift32, the same sequence every run, so the page draws the same each time.
    private float ChatRand()
    {
        uint state = _chatRng;
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        _chatRng = state;
        return state / 4294967296f; // 2^32
    }

    private static ChatChannel ChatMake(string name, string topic, int seed, int[] members)
    {
        return new ChatChannel
        {
            Name = name,
            Topic = topic,
            Seed = seed,
            Members = members,
            Placeholder = "Message #" + name,
            MembersTip = $"{members.Length + 1} members",
        };
    }

    private static ChatChannel ChatMakeDirect(string name, int who, int seed, string placeholder)
    {
        return new ChatChannel
        {
            Name = name,
            Direct = true,
            With = who,
            Seed = seed,
            Members = [who],
            Placeholder = placeholder,
        };
    }

    private void ChatInit()
    {
        _chatChannels =
        [
            ChatMake("general", "Studio news, lunch, and the plant delivery", 0, [1, 2, 3, 4, 5, 6]),
            ChatMake("design", "Work in progress: post early, post often", 1, [1, 2, 3, 4, 6]),
            ChatMake("launch", "Bluewater Dental site: go-live Tuesday 9:00", 2, [2, 4, 5]),
            ChatMake("random", "Gerald the seagull and other news", 3, [1, 2, 3, 4, 5, 6]),
            ChatMakeDirect("Ines Duarte", 1, 4, "Message Ines"),
            ChatMakeDirect("Felix Brandt", 4, 5, "Message Felix"),
            ChatMakeDirect("Kit Larsen", 6, 6, "Message Kit"),
        ];
        _chatCurrent = 1;
        const double HalfPastNine = 9.5 * 3600; // this morning, where the latest of each history is
        foreach (ChatChannel channel in _chatChannels)
        {
            channel.OldestAt = HalfPastNine;
            ChatOlder(channel, ChatHistoryBatch);
            channel.Rows.Reset(channel.Messages.Count);
        }
        _chatChannels[0].Unread = 3;
        _chatChannels[3].Unread = 1;
        _chatChannels[5].Unread = 2;
    }

    // Up to count older messages above the oldest one, walking back through the channel's history: through the
    // day, and into the days before.
    private void ChatOlder(ChatChannel channel, int count)
    {
        string[] lines = ChatLines[channel.Seed];
        count = Math.Min(count, lines.Length - channel.Back);
        var older = new ChatMessage[count];
        double at = channel.OldestAt;
        for (int index = count - 1; index >= 0; index--)
        {
            // Runs of a few messages minutes apart; now and then an hour or two, or the evening before.
            float roll = ChatRand();
            float secondsBefore = roll switch
            {
                < 0.55f => 40 + ChatRand() * 200,         // the same conversation: under five minutes
                < 0.9f => 900 + ChatRand() * 4000,        // later on: a quarter of an hour to an hour and a half
                _ => 9 * 3600 + ChatRand() * 9000,        // the evening before: nine to eleven and a half hours
            };
            at -= secondsBefore;
            string line = lines[lines.Length - 1 - channel.Back++];
            // About one in eight has hearts from up to three others, one in twelve a tick.
            int hearts = 0;
            if (ChatRand() < 0.12f)
                hearts = 1 + (int)(ChatRand() * Math.Min(3, channel.Members.Length));
            int checks = ChatRand() < 0.08f ? 1 : 0;
            older[index] = new ChatMessage
            {
                Id = _chatNextId++,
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
        channel.OlderPages = (lines.Length - channel.Back + ChatHistoryBatch - 1) / ChatHistoryBatch;
        channel.Messages.InsertRange(0, older);
    }

    // Someone in the channel other than the last to speak (now and then, you).
    private int ChatPick(ChatChannel channel, int lastWho)
    {
        for (int tries = 0; tries < 8; tries++)
        {
            int who = ChatRand() < 0.15f ? ChatYou : channel.Members[(int)(ChatRand() * channel.Members.Length)];
            if (who != lastWho)
                return who;
        }
        return channel.Members[0];
    }

    private double ChatNextTick() => _chatChannels == null || _page != Page.Chat ? double.PositiveInfinity : _chatNext;

    private void ChatTick(double now)
    {
        if (_chatChannels == null || _page != Page.Chat || now < _chatNext)
            return;
        if (double.IsNaN(_chatStart))
        {
            const double QuarterPastTwo = 14.25 * 3600; // in the afternoon, when the page opens
            _chatStart = now - QuarterPastTwo;
            _chatLiveAt = QuarterPastTwo + 2;
        }
        _chatClock = now - _chatStart;
        _chatNext = now + 0.25;

        foreach (ChatChannel channel in _chatChannels)
        {
            if (channel.Loading && _chatClock >= channel.LoadDue)
            {
                // History arrives: above what is being read, which stays put.
                int before = channel.Messages.Count;
                ChatOlder(channel, ChatHistoryBatch);
                channel.Loading = false;
                channel.Rows.Insert(0, channel.Messages.Count - before);
            }
        }

        if (_chatTypingIn >= 0 && _chatClock >= _chatTypingUntil)
        {
            ChatChannel channel = _chatChannels[_chatTypingIn];
            string[] say = _chatTypingReply ? ChatReplies[channel.Seed] : ChatLive[channel.Seed];
            // In turn, so none comes twice running.
            int turn = _chatTypingReply ? channel.Answered++ : channel.Said++;
            ChatPost(_chatTypingIn, _chatTypingWho, say[turn % say.Length]);
            // Whoever answered has read what you sent.
            if (_chatTypingReply)
            {
                for (int i = channel.Messages.Count - 2; i >= 0 && channel.Messages[i].Who == ChatYou; i--)
                    channel.Messages[i].Seen = true;
            }
            _chatTypingIn = -1;
            _chatLiveAt = _chatClock + 4 + ChatRand() * 6;
        }
        else if (_chatTypingIn < 0 && _chatClock >= _chatLiveAt)
        {
            // Someone starts typing somewhere: here more often than elsewhere.
            int index = ChatRand() < 0.55f ? _chatCurrent : (int)(ChatRand() * _chatChannels.Length);
            ChatChannel channel = _chatChannels[index];
            _chatTypingIn = index;
            int lastWho = channel.Messages.Count > 0 ? channel.Messages[^1].Who : -1;
            _chatTypingWho = channel.Direct ? channel.With : ChatPick(channel, lastWho);
            if (_chatTypingWho == ChatYou)
                _chatTypingWho = channel.Members[0];
            _chatTypingReply = false;
            _chatTypingUntil = _chatClock + 1.6 + ChatRand() * 2;
        }
        if (_chatFlash >= 0 && _chatClock >= _chatFlashUntil)
            _chatFlash = -1;
    }

    private void ChatPost(int channelIndex, int who, string text, int replyTo = -1)
    {
        ChatChannel channel = _chatChannels![channelIndex];
        channel.Messages.Add(new ChatMessage
        {
            Id = _chatNextId++,
            Who = who,
            Text = text,
            At = _chatClock,
            ReplyTo = replyTo,
        });
        channel.Rows.Add();
        if (who == ChatYou)
            return;
        if (channelIndex != _chatCurrent)
            channel.Unread++;
        else if (!channel.Rows.AtEnd)
            channel.NewBelow++;
    }

    private ChatMessage? ChatFind(ChatChannel channel, int id)
    {
        foreach (ChatMessage message in channel.Messages)
        {
            if (message.Id == id)
                return message;
        }
        return null;
    }

    private int ChatIndex(ChatChannel channel, int id)
    {
        for (int i = 0; i < channel.Messages.Count; i++)
        {
            if (channel.Messages[i].Id == id)
                return i;
        }
        return -1;
    }

    private void ShowChat(Ui<Command> ui)
    {
        if (_chatChannels == null)
            ChatInit();
        Theme theme = ui.Theme;
        Header(ui, "SHOWCASE", "Chat",
            "The team chat of a small design studio. Scroll up and older messages load above without moving what " +
            "you're reading. People talk while you watch; channels you're not in count what you missed. Enter " +
            "sends, Shift+Enter starts a new line; hover a message to react or reply.");
        ColorF shadow = new(0, 0, 0, theme.IsDark ? 0.25f : 0.04f);
        using (ui.Row(
            key: 2,
            fillWidth: true,
            height: 680,
            radius: Look.CardRadius,
            fill: theme.Surface,
            border: (1, theme.Border),
            clip: true,
            shadow: new BoxShadow(0, 1, 2, shadow)))
        {
            ChatSidebar(ui, 1, theme);
            ui.Box(key: 2, width: 1, fillHeight: true, fill: theme.Border, role: Role.Decoration);
            ChatConversation(ui, 3, theme);
        }
    }

    private void ChatSidebar(Ui<Command> ui, int key, Theme theme)
    {
        using (ui.Column(
            key: key,
            role: Role.Group,
            label: "Conversations",
            width: 248,
            fillHeight: true,
            padding: new Edges(12, 16, 12, 12),
            gap: 2,
            fill: theme.Background.WithAlpha(0.5f)))
        {
            using (ui.Row(key: 1, fillWidth: true, gap: 10, alignItems: Align.Center, padding: new Edges(6, 0, 6, 12)))
            {
                ColorF logoFrom = ColorF.FromRgb(0x14A894).ReadableOn(ColorF.White);
                ColorF logoTo = ColorF.FromRgb(0x4F8CFF).ReadableOn(ColorF.White);
                using (ui.Column(
                    key: 1,
                    role: Role.Decoration,
                    size: 30,
                    center: true,
                    radius: 9).LinearGradient(logoFrom, logoTo, 135))
                    ui.Text("L", key: 1, bold: true, textColor: ColorF.White);
                using (ui.Column(key: 2, gap: 1))
                {
                    ui.Text("Lanternfish Studio", key: 1, bold: true);
                    ui.Text("7 people", key: 2, fontSize: Look.Caption, textColor: theme.MutedText);
                }
            }
            ui.Text(
                "CHANNELS",
                key: 2,
                padding: new Edges(8, 8, 8, 4),
                fontSize: Look.Caption - 1,
                bold: true,
                textColor: theme.MutedText);
            for (int i = 0; i < 4; i++)
                ChatEntry(ui, 10 + i, theme, i);
            ui.Text(
                "DIRECT MESSAGES",
                key: 3,
                padding: new Edges(8, 16, 8, 4),
                fontSize: Look.Caption - 1,
                bold: true,
                textColor: theme.MutedText);
            for (int i = 4; i < _chatChannels!.Length; i++)
                ChatEntry(ui, 10 + i, theme, i);
        }
    }

    private void ChatEntry(Ui<Command> ui, int key, Theme theme, int entry)
    {
        ChatChannel channel = _chatChannels![entry];
        bool open = entry == _chatCurrent;
        bool unread = channel.Unread > 0;
        ColorF fill = open ? theme.Selection : ColorF.Transparent;
        ColorF hover = open ? theme.Selection : theme.Hover;
        ColorF ink = unread || open ? theme.Text : theme.MutedText;
        using (ui.Row(
            key: key,
            role: Role.Tab,
            label: channel.Name,
            fillWidth: true,
            height: 34,
            gap: 10,
            padding: (8, 0),
            alignItems: Align.Center,
            radius: 8,
            fill: fill,
            hoverFill: hover,
            pressedFill: theme.Pressed,
            onClick: new Msg(Act.ChatOpen, entry)).Selected(open))
        {
            if (channel.Direct)
            {
                using (ui.Column(key: 1, size: 22, role: Role.Decoration))
                {
                    ChatFace(ui, 1, channel.With, 22);
                    ColorF status = channel.With == ChatAway ? theme.Warning : theme.Success;
                    ui.Box(key: 2, size: 9, radius: 5, fill: status, border: (2, theme.Surface), absolute: (15, 15));
                }
            }
            else
            {
                ui.Icon(Look.Hash, key: 1, size: 16, textColor: ink, role: Role.Decoration);
            }
            ui.Text(channel.Name, key: 2, grow: true, ellipsis: true, textColor: ink).Bold(unread);
            if (unread)
            {
                ui.Text(
                    $"{channel.Unread}",
                    key: 3,
                    label: "unread",
                    padding: (7, 1),
                    radius: 9,
                    fill: theme.Accent,
                    textColor: theme.OnAccent,
                    fontSize: Look.Caption,
                    bold: true,
                    transition: Transition.Zoom());
            }
        }
    }

    private static Element<Command> ChatFace(Ui<Command> ui, int key, int who, float size)
    {
        using (Element<Command> face = ui.Column(
            key: key,
            role: Role.Decoration,
            size: size,
            center: true,
            radius: size / 2,
            fill: ChatColours[who].ReadableOn(ColorF.White)))
        {
            ui.Text(ChatInitials[who], key: 1, fontSize: size * 0.36f, bold: true, textColor: ColorF.White);
            return face;
        }
    }

    private void ChatConversation(Ui<Command> ui, int key, Theme theme)
    {
        ChatChannel channel = _chatChannels![_chatCurrent];
        using (ui.Column(key: key, share: true, fillHeight: true))
        {
            ChatTitle(ui, 1, theme, channel);
            ui.Box(key: 2, fillWidth: true, height: 1, fill: theme.Border, role: Role.Decoration);

            // The messages, and over them the history loading at the top and the way back to the latest at the
            // bottom.
            using (ui.Column(key: 3, fillWidth: true, grow: true))
            {
                using (Element<Command> list = ui.Column(
                    key: "chat-list",
                    role: Role.List,
                    label: "Messages",
                    fillWidth: true,
                    grow: true,
                    padding: new Edges(0, 12, 0, 8),
                    scrollbars: true).Virtualize(channel.Rows, new Msg(Act.ChatEdges)).StickToEnd())
                {
                    VirtualWindow rows = list.RowsOnScreen;
                    for (int i = rows.First; i < rows.End; i++)
                        ChatRow(ui, theme, channel, i);
                }
                if (channel.Loading)
                {
                    ColorF shadow = new(0, 0, 0, 0.12f);
                    using (ui.Row(
                        key: 2,
                        gap: 8,
                        padding: (12, 6),
                        alignItems: Align.Center,
                        radius: 16,
                        fill: theme.Surface,
                        border: (1, theme.Border),
                        transition: Transition.Fade(),
                        shadow: new BoxShadow(0, 2, 8, shadow)).Pin(Align.Center, Align.Start, 0, 12))
                    {
                        ui.Spinner(key: 1, size: 14, label: "Loading");
                        ui.Text("Loading earlier messages", key: 2, fontSize: Look.Small, textColor: theme.MutedText);
                    }
                }
                if (!channel.Rows.AtEnd)
                    ChatJumpToLatest(ui, 3, theme, channel);
            }

            ChatComposer(ui, 4, theme, channel);
        }
    }

    // Who and what this is.
    private static void ChatTitle(Ui<Command> ui, int key, Theme theme, ChatChannel channel)
    {
        using (ui.Row(key: key, fillWidth: true, height: 60, padding: (20, 0), gap: 12, alignItems: Align.Center))
        {
            if (channel.Direct)
                ChatFace(ui, 1, channel.With, 30);
            else
                ui.Icon(Look.Hash, key: 1, size: 20, textColor: theme.MutedText, role: Role.Decoration);
            using (ui.Column(key: 2, grow: true, gap: 2))
            {
                ui.Text(channel.Name, key: 1, fontSize: Look.Lead, bold: true);
                if (channel.Direct)
                {
                    string presence = channel.With == ChatAway ? "Away · back at four" : "Active now";
                    ui.Text(presence, key: 2, fontSize: Look.Caption, textColor: theme.MutedText);
                }
                else
                {
                    ui.Text(channel.Topic, key: 2, fontSize: Look.Caption, textColor: theme.MutedText, ellipsis: true);
                }
            }
            if (!channel.Direct)
            {
                // Up to four faces, each 26 px and overlapping the last by 8.
                int faces = Math.Min(4, channel.Members.Length);
                int stackWidth = 26 + 18 * (faces - 1);
                using (ui.Column(key: 3, width: stackWidth, height: 26, tooltip: channel.MembersTip))
                {
                    for (int i = 0; i < faces; i++)
                        ChatFace(ui, i + 1, channel.Members[i], 26).Absolute(18 * i, 0).Border(2, theme.Surface);
                }
            }
        }
    }

    // Shown when scrolled up from the latest: a way back down, counting what came in meanwhile.
    private static void ChatJumpToLatest(Ui<Command> ui, int key, Theme theme, ChatChannel channel)
    {
        bool hasNew = channel.NewBelow > 0;
        ColorF fill = hasNew ? theme.Accent : theme.Surface;
        ColorF border = hasNew ? theme.Accent : theme.Border;
        ColorF hover = hasNew ? ColorF.Over(theme.Accent, theme.Hover) : theme.Hover;
        ColorF ink = hasNew ? theme.OnAccent : theme.Text;
        ColorF shadow = new(0, 0, 0, 0.16f);
        using (ui.Row(
            key: key,
            role: Role.Button,
            label: "Jump to latest",
            gap: 8,
            padding: (14, 8),
            alignItems: Align.Center,
            radius: 18,
            fill: fill,
            border: (1, border),
            hoverFill: hover,
            onClick: new Msg(Act.ChatLatest),
            transition: Transition.Slide(TransitionEdge.Bottom),
            shadow: new BoxShadow(0, 2, 10, shadow)).Pin(Align.Center, Align.End, 0, -14))
        {
            ui.Icon(Look.Arrow, key: 1, size: 14, textColor: ink, role: Role.Decoration).Rotate(90);
            if (hasNew)
            {
                ui.Text(
                    $"{channel.NewBelow} new {(channel.NewBelow == 1 ? "message" : "messages")}",
                    key: 2,
                    fontSize: Look.Small,
                    bold: true,
                    textColor: ink);
            }
            else
            {
                ui.Text("Jump to latest", key: 2, fontSize: Look.Small, bold: true, textColor: ink);
            }
        }
    }

    // A message: the day it starts if it's the first that day, then who and when unless it follows on from the
    // same person.
    private void ChatRow(Ui<Command> ui, Theme theme, ChatChannel channel, int index)
    {
        ChatMessage message = channel.Messages[index];
        ChatMessage? previous = index > 0 ? channel.Messages[index - 1] : null;
        int day = (int)Math.Floor(message.At / ChatDaySeconds);
        bool newDay = previous == null || (int)Math.Floor(previous.At / ChatDaySeconds) != day;
        // Within five minutes of the same person's last, and not a reply: no face or name again.
        bool follows = !newDay && previous!.Who == message.Who && message.At - previous.At < 300 && message.ReplyTo < 0;
        Span<char> buffer = stackalloc char[40];
        using (ui.Column(key: message.Id, fillWidth: true))
        {
            if (index == 0 && channel.OlderPages == 0)
                ChatStart(ui, theme, channel);
            if (newDay)
            {
                using (ui.Row(
                    key: 1,
                    role: Role.Decoration,
                    fillWidth: true,
                    padding: (20, 14),
                    gap: 12,
                    alignItems: Align.Center))
                {
                    ui.Box(key: 1, grow: true, height: 1, fill: theme.Border);
                    ui.Text(
                        ChatDay(buffer, day),
                        key: 2,
                        fontSize: Look.Caption,
                        bold: true,
                        textColor: theme.MutedText);
                    ui.Box(key: 3, grow: true, height: 1, fill: theme.Border);
                }
            }
            bool lit = message.Id == _chatFlash;
            ColorF flash = theme.Accent.WithAlpha(0.14f);
            ColorF fill = lit ? flash : ColorF.Transparent;
            ColorF hover = lit ? flash : theme.Hover;
            float top = follows ? 2 : 8;
            using (ui.Row(
                key: 2,
                role: Role.ListItem,
                label: message.Text,
                fillWidth: true,
                padding: new Edges(20, top, 20, 2),
                gap: 12,
                alignItems: Align.Start,
                fill: fill,
                hoverFill: hover,
                animate: theme.Spring))
            {
                if (follows)
                {
                    ui.Text(
                        ChatTime(buffer, message.At),
                        key: 1,
                        width: 36,
                        padding: new Edges(0, 2, 0, 0),
                        fontSize: Look.Caption - 1,
                        textColor: theme.MutedText,
                        textAlign: TextAlign.End).ShowOnHover();
                }
                else
                {
                    ChatFace(ui, 1, message.Who, 36);
                }
                ChatBody(ui, 2, theme, channel, index, follows, buffer);
                // On hover: react or reply.
                ColorF shadow = new(0, 0, 0, 0.1f);
                using (ui.Row(
                    key: 3,
                    gap: 2,
                    padding: 2,
                    radius: 8,
                    fill: theme.Surface,
                    border: (1, theme.Border),
                    shadow: new BoxShadow(0, 1, 4, shadow)).ShowOnHover())
                {
                    ChatTool(ui, 1, theme, Look.Heart, "Love", new Msg(Act.ChatHeart, message.Id));
                    ChatTool(ui, 2, theme, Look.Check, "Done", new Msg(Act.ChatCheck, message.Id));
                    ChatTool(ui, 3, theme, Look.Undo, "Reply", new Msg(Act.ChatReply, message.Id));
                }
            }
        }
    }

    // Who and when (unless it follows on), what it replies to, what it says, its reactions, and whether yours was
    // seen.
    private void ChatBody(
        Ui<Command> ui, int key, Theme theme, ChatChannel channel, int index, bool follows, Span<char> buffer)
    {
        ChatMessage message = channel.Messages[index];
        using (ui.Column(key: key, grow: true, gap: 3))
        {
            if (!follows)
            {
                using (ui.Row(key: 1, gap: 8, alignItems: Align.End))
                {
                    ui.Text(ChatPeople[message.Who], key: 1, bold: true);
                    ui.Text(ChatTime(buffer, message.At), key: 2, fontSize: Look.Caption, textColor: theme.MutedText);
                }
            }
            if (message.ReplyTo >= 0 && ChatFind(channel, message.ReplyTo) is { } quoted)
            {
                using (ui.Row(
                    key: 2,
                    role: Role.Link,
                    label: "Go to the message replied to",
                    gap: 8,
                    padding: (10, 6),
                    maxWidth: 520,
                    radius: 8,
                    fill: theme.Track,
                    hoverFill: theme.Hover,
                    onClick: new Msg(Act.ChatQuote, message.ReplyTo)))
                {
                    ui.Box(
                        key: 1,
                        width: 3,
                        height: 32,
                        radius: 2,
                        fill: ChatColours[quoted.Who],
                        role: Role.Decoration);
                    using (ui.Column(key: 2, grow: true, gap: 1))
                    {
                        ui.Text(ChatPeople[quoted.Who], key: 1, fontSize: Look.Caption, bold: true);
                        ui.Text(quoted.Text, key: 2, fontSize: Look.Small, textColor: theme.MutedText, ellipsis: true);
                    }
                }
            }
            ui.Text(message.Text, key: 3, wrap: true, lineHeight: 1.4f, maxWidth: 620).Selectable();
            int hearts = message.Hearts + (message.MyHeart ? 1 : 0);
            int checks = message.Checks + (message.MyCheck ? 1 : 0);
            if (hearts + checks > 0)
            {
                using (ui.Row(key: 4, gap: 6, padding: new Edges(0, 2, 0, 0)))
                {
                    var heart = new Msg(Act.ChatHeart, message.Id);
                    var check = new Msg(Act.ChatCheck, message.Id);
                    if (hearts > 0)
                        ChatReaction(ui, 1, theme, Look.Heart, hearts, message.MyHeart, heart);
                    if (checks > 0)
                        ChatReaction(ui, 2, theme, Look.Check, checks, message.MyCheck, check);
                }
            }
            if (message.Who == ChatYou && index == channel.Messages.Count - 1)
            {
                string status;
                if (!message.Seen)
                    status = "Sent";
                else if (channel.Direct)
                    status = ChatSeenBy[channel.With];
                else
                    status = "Seen";
                ui.Text(status, key: 5, fontSize: Look.Caption, textColor: theme.MutedText);
            }
        }
    }

    private static void ChatStart(Ui<Command> ui, Theme theme, ChatChannel channel)
    {
        using (ui.Column(key: 9, fillWidth: true, padding: new Edges(20, 20, 20, 10), gap: 6))
        {
            if (channel.Direct)
            {
                ChatFace(ui, 1, channel.With, 52);
            }
            else
            {
                using (ui.Column(key: 1, size: 52, radius: 14, fill: theme.Track, center: true, role: Role.Decoration))
                    ui.Icon(Look.Hash, key: 1, size: 26, textColor: theme.MutedText);
            }
            // Each its own ui.Text($"…"): an interpolation inside a ?: is made into a string first, every render.
            Element<Command> title, about;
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
            about.Key(3).TextColor(theme.MutedText).Wrap();
        }
    }

    private static void ChatReaction(
        Ui<Command> ui, int key, Theme theme, GpuCs.Imaging.VectorPath icon, int count, bool mine, Msg click)
    {
        ColorF tint = theme.Accent.WithAlpha(0.14f);
        ColorF fill = mine ? tint : theme.Track;
        ColorF border = mine ? theme.Accent : ColorF.Transparent;
        ColorF hover = mine ? theme.Accent.WithAlpha(0.22f) : theme.Hover;
        ColorF ink = mine ? theme.Readable(theme.Accent, tint) : theme.Readable(theme.MutedText, theme.Track);
        string name = icon == Look.Heart ? "Love" : "Done";
        using (ui.Row(
            key: key,
            role: Role.Button,
            label: name,
            gap: 5,
            padding: (8, 3),
            alignItems: Align.Center,
            radius: 12,
            fill: fill,
            border: (1, border),
            hoverFill: hover,
            onClick: click,
            transition: Transition.Zoom()).Selected(mine))
        {
            ui.Icon(icon, key: 1, size: 12, textColor: ink, role: Role.Decoration);
            ui.Text($"{count}", key: 2, fontSize: Look.Caption, bold: true, textColor: ink);
        }
    }

    private static void ChatTool(
        Ui<Command> ui,
        int key,
        Theme theme,
        GpuCs.Imaging.VectorPath icon,
        string tip,
        Msg click)
    {
        using (ui.Column(
            key: key,
            role: Role.Button,
            label: tip,
            size: 28,
            center: true,
            radius: 6,
            hoverFill: theme.Hover,
            pressedFill: theme.Pressed,
            onClick: click,
            tooltip: tip))
            ui.Icon(icon, key: 1, size: 15, textColor: theme.MutedText, role: Role.Decoration);
    }

    private void ChatComposer(Ui<Command> ui, int key, Theme theme, ChatChannel channel)
    {
        using (ui.Column(key: key, fillWidth: true, padding: new Edges(20, 0, 20, 16), gap: 6))
        {
            // Who is typing, in this channel.
            using (ui.Row(key: 1, fillWidth: true, height: 20, gap: 6, alignItems: Align.Center))
            {
                if (_chatTypingIn == _chatCurrent)
                {
                    using (ui.Row(key: _chatTypingWho, gap: 6, alignItems: Align.Center, transition: Transition.Fade()))
                    {
                        // Three dots bouncing one after another.
                        for (int dot = 0; dot < 3; dot++)
                        {
                            ui.Box(
                                key: dot + 1,
                                role: Role.Decoration,
                                size: 5,
                                radius: 3,
                                fill: theme.MutedText).Bounce(1.1f, 0.8f, dot * 0.15f);
                        }
                        ui.Text(ChatTyping[_chatTypingWho], key: 9, fontSize: Look.Caption, textColor: theme.MutedText);
                    }
                }
            }
            using (ui.Column(
                key: 2,
                fillWidth: true,
                radius: 12,
                fill: theme.Field,
                border: (1, theme.FieldBorder)).RingsFocus())
            {
                if (_chatReplyTo >= 0 && ChatFind(channel, _chatReplyTo) is { } quoted)
                {
                    using (ui.Row(
                        key: 1,
                        fillWidth: true,
                        gap: 8,
                        padding: new Edges(12, 8, 6, 0),
                        alignItems: Align.Center,
                        transition: Transition.Fade()))
                    {
                        ui.Icon(Look.Undo, key: 1, size: 14, textColor: theme.AccentText, role: Role.Decoration);
                        ui.Text(
                            ChatReplying[quoted.Who],
                            key: 2,
                            fontSize: Look.Caption,
                            bold: true,
                            textColor: theme.AccentText);
                        ui.Text(
                            quoted.Text,
                            key: 3,
                            fontSize: Look.Caption,
                            textColor: theme.MutedText,
                            ellipsis: true,
                            grow: true);
                        ChatTool(ui, 4, theme, Look.Plus, "Cancel reply", new Msg(Act.ChatReplyCancel));
                    }
                }
                using (ui.Row(key: 2, fillWidth: true, gap: 6, padding: 6, alignItems: Align.End))
                {
                    ui.TextField(
                        channel.Draft,
                        channel.Placeholder,
                        key: "chat-box",
                        label: "Message",
                        grow: true,
                        maxHeight: 140,
                        padding: (8, 7),
                        fill: ColorF.Transparent,
                        border: (0, ColorF.Transparent),
                        onChange: new Msg(Act.ChatDraft)).OnKey(channel.Keys, new Msg(Act.ChatKey));
                    bool empty = ChatBlank(channel.Draft);
                    ColorF fill = empty ? theme.Track : theme.Accent;
                    ColorF hover = empty ? theme.Track : ColorF.Over(theme.Accent, theme.Hover);
                    ColorF ink = empty ? theme.MutedText : theme.OnAccent;
                    using (ui.Column(
                        key: 2,
                        role: Role.Button,
                        label: "Send",
                        disabled: empty,
                        size: 34,
                        center: true,
                        radius: 9,
                        fill: fill,
                        hoverFill: hover,
                        onClick: new Msg(Act.ChatSend),
                        tooltip: "Send (Enter)",
                        animate: theme.Spring))
                        ui.Icon(Look.Arrow, key: 1, size: 16, textColor: ink, role: Role.Decoration);
                }
            }
        }
    }

    private static bool ChatBlank(TextEditor editor)
    {
        foreach (char character in editor.Text)
        {
            if (!char.IsWhiteSpace(character))
                return false;
        }
        return true;
    }

    private static ReadOnlySpan<char> ChatTime(Span<char> buffer, double at)
    {
        double secondsIntoDay = at - Math.Floor(at / ChatDaySeconds) * ChatDaySeconds;
        int hours = (int)(secondsIntoDay / 3600);
        int minutes = (int)(secondsIntoDay / 60) % 60;
        return buffer.TryWrite($"{hours:00}:{minutes:00}", out int length) ? buffer[..length] : default;
    }

    private static ReadOnlySpan<char> ChatDay(Span<char> buffer, int day)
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
            written = buffer.TryWrite($"{ChatDays[weekday]} {date} November", out length);
        else
            written = buffer.TryWrite($"{ChatDays[weekday]} {31 + date} October", out length);
        return written ? buffer[..length] : default;
    }

    private void ChatSend(ChatChannel channel)
    {
        if (ChatBlank(channel.Draft))
            return;
        string text = channel.Draft.Text.ToString().Trim();
        ChatPost(_chatCurrent, ChatYou, text, _chatReplyTo);
        channel.Draft.SetText("");
        _chatReplyTo = -1;
        channel.NewBelow = 0;
        // What you send is read and answered, typing first.
        if (_chatTypingIn < 0 || _chatTypingIn == _chatCurrent)
        {
            _chatTypingIn = _chatCurrent;
            _chatTypingWho = channel.Direct ? channel.With : ChatPick(channel, ChatYou);
            if (_chatTypingWho == ChatYou)
                _chatTypingWho = channel.Members[0];
            _chatTypingReply = true;
            _chatTypingUntil = _chatClock + 1.4 + ChatRand() * 1.5;
            _chatNext = 0;
        }
        // Sending from up the history goes to the end to show it.
        if (!channel.Rows.AtEnd)
            ScrollToRow("chat-list", channel.Messages.Count - 1);
    }

    private void UpdateChat(UiContext ctx, Msg msg)
    {
        if (_chatChannels == null)
            return;
        ChatChannel channel = _chatChannels[_chatCurrent];
        switch (msg.Action)
        {
            case Act.ChatOpen:
                if (msg.Id == _chatCurrent)
                    break;
                _chatCurrent = msg.Id;
                _chatReplyTo = -1;
                _chatChannels[_chatCurrent].Unread = 0;
                if (_chatChannels[_chatCurrent].Rows.AtEnd)
                    _chatChannels[_chatCurrent].NewBelow = 0;
                Focus("chat-box");
                break;
            case Act.ChatEdges:
                if (channel.Rows.AtEnd)
                    channel.NewBelow = 0;
                if (channel.Rows.NearStart && channel.OlderPages > 0 && !channel.Loading)
                {
                    channel.Loading = true;
                    channel.LoadDue = _chatClock + 0.6 + ChatRand() * 0.5;
                }
                break;
            case Act.ChatLatest:
                channel.NewBelow = 0;
                ScrollToRow("chat-list", channel.Messages.Count - 1);
                break;
            case Act.ChatKey:
                if (channel.Keys.Is(Keys.Enter) || channel.Keys.Is(Keys.KeypadEnter))
                    ChatSend(channel);
                else if (channel.Keys.Is(Keys.Escape) && _chatReplyTo >= 0)
                    _chatReplyTo = -1;
                else
                    channel.Keys.Handled = false;
                break;
            case Act.ChatSend:
                ChatSend(channel);
                Focus("chat-box");
                break;
            case Act.ChatDraft:
                break;
            case Act.ChatHeart or Act.ChatCheck:
                if (ChatFind(channel, msg.Id) is not { } message)
                    break;
                if (msg.Action == Act.ChatHeart)
                    message.MyHeart = !message.MyHeart;
                else
                    message.MyCheck = !message.MyCheck;
                break;
            case Act.ChatReply:
                _chatReplyTo = msg.Id;
                Focus("chat-box");
                break;
            case Act.ChatReplyCancel:
                _chatReplyTo = -1;
                break;
            case Act.ChatQuote:
                int index = ChatIndex(channel, msg.Id);
                if (index < 0)
                    break;
                ScrollToRow("chat-list", index);
                _chatFlash = msg.Id;
                _chatFlashUntil = _chatClock + 1.6;
                break;
        }
    }
}
