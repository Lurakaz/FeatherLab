using System;
using System.Collections.Generic;
using System.Text;

namespace FeatherLab
{
    /// <summary>Who reads an answer.</summary>
    internal enum Look
    {
        /// <summary>A log file, a bot or another plugin: text and nothing else.</summary>
        Plain,

        /// <summary>The server console. It shows a color tag that is open and closed within one line, and prints that line by itself.</summary>
        Console,

        /// <summary>Remote Admin's text window: Unity's rich text.</summary>
        Admin,
    }

    /// <summary>How a line is meant.</summary>
    internal enum Tone
    {
        Normal,
        Good,

        /// <summary>Of no importance now (something that is switched off).</summary>
        Dim,

        /// <summary>Something the owner of the server should know.</summary>
        Warning,
    }

    /// <summary>What one part of FeatherLab says about itself.</summary>
    internal struct Part
    {
        public enum Kind
        {
            Works,

            /// <summary>Nothing is wrong: it has had nothing to do yet.</summary>
            Waits,

            /// <summary>Switched off in the settings.</summary>
            Off,

            /// <summary>It should work and does not; the game does this by itself.</summary>
            Broken,
        }

        public Kind State;
        public string Text;

        public static Part Works(string text)
        {
            return new Part { State = Kind.Works, Text = text };
        }

        public static Part Waits(string text)
        {
            return new Part { State = Kind.Waits, Text = text };
        }

        /// <param name="setting">The setting that says so, for example "rest_idle_doors is off".</param>
        public static Part Off(string setting)
        {
            return new Part { State = Kind.Off, Text = "off (" + setting + ")" };
        }

        public static Part Broken(string why)
        {
            return new Part { State = Kind.Broken, Text = "does not work: " + why };
        }

        public Tone Tone
        {
            get { return State == Kind.Broken ? Tone.Warning : State == Kind.Off ? Tone.Dim : Tone.Normal; }
        }
    }

    /// <summary>
    /// An answer for the console or Remote Admin: a title, headings, and under them rows of a name and what there is to say about it, in two
    /// columns. The console and Remote Admin's text window (RobotoMono) both give every letter the same width, so spaces are all it takes.
    /// </summary>
    internal sealed class Page
    {
        /// <summary>Letters in a line. Remote Admin's window has room for 80; the server console puts the time, 33 letters, in front.</summary>
        public const int Width = 78;

        /// <summary>The width of the names' column.</summary>
        public const int Names = 12;

        private enum Kind
        {
            Title,
            Heading,
            Row,
            Raw,
        }

        private struct Line
        {
            public Kind Kind;
            public string Name, Text;
            public Tone Tone;
        }

        private readonly List<Line> _lines = new List<Line>();

        public bool Empty
        {
            get { return _lines.Count == 0; }
        }

        public Page Title(string text, Tone tone = Tone.Good)
        {
            _lines.Add(new Line { Kind = Kind.Title, Text = text, Tone = tone });
            return this;
        }

        public Page Heading(string text)
        {
            _lines.Add(new Line { Kind = Kind.Heading, Text = text.ToUpperInvariant() });
            return this;
        }

        /// <summary>A heading, and something about it that stays as it is written.</summary>
        public Page Heading(string text, string about)
        {
            _lines.Add(new Line { Kind = Kind.Heading, Text = text.ToUpperInvariant() + about });
            return this;
        }

        /// <summary>A name and its text, which goes on under itself where the line ends, and where it has a line break. Without a name it belongs to the row above.</summary>
        public Page Row(string name, string text, Tone tone = Tone.Normal)
        {
            _lines.Add(new Line { Kind = Kind.Row, Name = name ?? "", Text = text, Tone = tone });
            return this;
        }

        public Page Row(string name, Part part)
        {
            return Row(name, part.Text, part.Tone);
        }

        /// <summary>A line that is laid out already (a table).</summary>
        public Page Raw(string text, Tone tone = Tone.Normal)
        {
            _lines.Add(new Line { Kind = Kind.Raw, Text = text, Tone = tone });
            return this;
        }

        // ---- laying it out ---------------------------------------------------------------------------------------------------------

        // Remote Admin's window is dark. A success is green there and in the console anyway, so nothing here depends on the color alone.
        private const string TitleColor = "#FFFFFF", HeadingColor = "#FFC857", NameColor = "#8FB3C9", TextColor = "#E6ECF0", DimColor = "#8A959E", GoodColor = "#7BD88F", WarningColor = "#FF9F5A";

        public string Text(Look look)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < _lines.Count; i++)
            {
                Line line = _lines[i];
                // The console prints whatever has a color of its own as an entry by itself: a break behind it would begin the next one with an empty line.
                if (i > 0 && !(look == Look.Console && Alone(_lines[i - 1])))
                {
                    sb.Append('\n');
                    if (line.Kind == Kind.Heading && look != Look.Console) sb.Append('\n');
                }
                switch (line.Kind)
                {
                    case Kind.Title:
                        Color(sb, look, Clean(look, line.Text), look == Look.Admin ? line.Tone == Tone.Warning ? WarningColor : TitleColor : "white");
                        break;
                    case Kind.Heading:
                        Color(sb, look, Clean(look, line.Text), look == Look.Admin ? HeadingColor : "yellow");
                        break;
                    case Kind.Raw:
                        if (look == Look.Admin) Color(sb, look, Clean(look, line.Text), Of(line.Tone));
                        else sb.Append(Clean(look, line.Text));
                        break;
                    default:
                        Lay(sb, look, line);
                        break;
                }
            }
            return sb.ToString();
        }

        private static bool Alone(Line line)
        {
            return line.Kind == Kind.Title || line.Kind == Kind.Heading;
        }

        private static void Lay(StringBuilder sb, Look look, Line line)
        {
            string name = line.Name.PadRight(Names);
            if (look == Look.Admin && line.Name.Length > 0) Color(sb, look, Clean(look, name), NameColor);
            else sb.Append(Clean(look, name));
            string[] parts = Clean(look, line.Text ?? "").Split('\n');
            // A long name pushes only its own first line.
            for (int i = 0; i < parts.Length; i++) parts[i] = Wrap(parts[i], Width - (i == 0 ? Math.Max(Names, name.Length) : Names), Width - Names, Names);
            string text = string.Join("\n" + new string(' ', Names), parts);
            if (look == Look.Admin) Color(sb, look, text, Of(line.Tone));
            else sb.Append(text);
        }

        private static string Of(Tone tone)
        {
            return tone == Tone.Warning ? WarningColor : tone == Tone.Dim ? DimColor : tone == Tone.Good ? GoodColor : TextColor;
        }

        private static void Color(StringBuilder sb, Look look, string text, string color)
        {
            if (look == Look.Plain || text.Length == 0) sb.Append(text);
            else sb.Append("<color=").Append(color).Append('>').Append(text).Append("</color>");
        }

        /// <summary>No tags of anybody else: Remote Admin would follow them, and the console cuts a colored line at the first one.</summary>
        private static string Clean(Look look, string text)
        {
            return look == Look.Plain ? text : text.Replace('<', '(').Replace('>', ')');
        }

        /// <summary>Breaks a text between its words so that no line is longer than there is room for.</summary>
        internal static string Wrap(string text, int first, int others, int indent)
        {
            if (text.Length <= first) return text;
            var sb = new StringBuilder();
            int room = first, used = 0;
            foreach (string word in text.Split(' '))
            {
                if (used > 0 && used + 1 + word.Length > room)
                {
                    sb.Append('\n').Append(' ', indent);
                    room = others;
                    used = 0;
                }
                else if (used > 0)
                {
                    sb.Append(' ');
                    used++;
                }
                sb.Append(word);
                used += word.Length;
            }
            return sb.ToString();
        }
    }
}
