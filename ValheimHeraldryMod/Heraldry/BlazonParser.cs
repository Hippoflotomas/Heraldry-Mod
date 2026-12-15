using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ValheimHeraldryMod.Heraldry
{
    /// <summary>
    ///     Hand-written recursive-descent blazon parser. Field first, then ordinaries and charges in order.
    ///     Every word gets a status and optional message (for the editor's underlines); after an error the
    ///     parser skips the word and carries on, so all problems show at once rather than only the first.
    ///     Deterministic and Unity-free, so a dedicated server can run it too.
    /// </summary>
    public sealed class BlazonParser
    {
        private sealed class Tok
        {
            public string Text;     // lower case, accents removed
            public WordNote Note;
            /// <summary>A comma or semicolon came just before this word.</summary>
            public bool AfterComma;
            /// <summary>
            ///     A group in parentheses ("(Azure, a mullet or)"): the text inside and where it starts in the blazon.
            ///     Only an inescutcheon's own arms use one (2026-12-14).
            /// </summary>
            public string Inner;
            public int InnerStart;
        }

        private readonly List<Tok> toks = new List<Tok>();
        private readonly Blazon result = new Blazon();
        private readonly List<Tincture> mentioned = new List<Tincture>(); // for "of the first" etc.
        private int pos;
        /// <summary>Ordinaries still waiting for a tincture given later ("a chevron between three mullets argent").</summary>
        private readonly List<Ordinary> awaitingTincture = new List<Ordinary>();
        /// <summary>The charge group just parsed, for a following "in pale" or "two and one".</summary>
        private Charge lastCharge;
        /// <summary>"in chief three mullets": a placement waiting for the charges that follow it.</summary>
        private Placement pendingPlacement;
        private const string NeedsArt = "this charge needs art; shown as a placeholder roundel for now";

        public static Blazon Parse(string text)
        {
            text = text ?? "";
            // A secret code: the whole text stands for a fixed design (SecretCodes); one word, with a playful note
            string visible = BlazonText.Visible(text);
            if (Lexicon.SecretsAllowed() && SecretCodes.TryExpand(visible, out string expansion, out string note))
            {
                var b = new BlazonParser(expansion, trusted: true).Run();
                int start = visible.Length - visible.TrimStart().Length;
                b.Text = visible;
                b.Words.Clear();
                b.Messages.Clear();
                b.Words.Add(new WordNote { Start = start, Length = visible.Trim().Length, Word = visible.Trim(), Status = WordStatus.Correct, Message = note });
                b.IsSecret = true;
                return b;
            }
            return new BlazonParser(text).Run();
        }

        /// <summary>The first thing worth telling the player ("'100': between two and sixteen pieces"), or null.</summary>
        public static string FirstProblem(Blazon b)
        {
            if (b == null) return null;
            foreach (var w in b.Words)
                if (w.Status == WordStatus.Wrong)
                    return $"'{w.Word}': {w.Message ?? "not understood"}";
            if (b.Messages.Count > 0) return b.Messages[0];
            foreach (var w in b.Words)
                if (w.Status == WordStatus.Unsupported)
                    return $"'{w.Word}': {w.Message ?? "not supported yet"}";
            return null;
        }

        /// <summary>A secret code's own expansion: may use the logos and its inscriptions are always shown.</summary>
        private readonly bool trusted;

        private BlazonParser(string text, bool trusted = false)
        {
            this.trusted = trusted;
            // A stored blazon may end in a hidden tail of picture fingerprints (BlazonText); words are in the visible part
            tail = BlazonText.Hashes(text);
            text = BlazonText.Visible(text);
            result.Text = text;
            Tokenize(text);
        }

        /// <summary>
        ///     An inescutcheon's own arms, inside the parentheses (2026-12-14). Its bracketed charges carry on the outer
        ///     blazon's count, so the hidden tail of picture fingerprints (one list for the whole text) still lines up.
        /// </summary>
        private BlazonParser(string inner, bool trusted, string[] outerTail, int firstPack)
        {
            this.trusted = trusted;
            tail = outerTail;
            packCount = firstPack;
            nested = true;
            result.Text = inner;
            Tokenize(inner);
        }

        /// <summary>Parsing an inescutcheon's arms: no parentheses (one level only), no tattering.</summary>
        private readonly bool nested;

        private readonly string[] tail;
        private int packCount; // bracketed charges seen so far: each one's place in the tail

        // ------------------------------------------------------------------ tokens

        private void Tokenize(string text)
        {
            int i = 0;
            bool comma = false;
            while (i < text.Length)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }
                int start = i;
                if (c == '[')
                {
                    // [wolf]: a charge from a charge pack. Like quotes, the text keeps its brackets.
                    i++;
                    while (i < text.Length && text[i] != ']') i++;
                    bool closed = i < text.Length;
                    if (closed) i++;
                    string inner = text.Substring(start + 1, (closed ? i - 1 : i) - start - 1);
                    var bn = new WordNote { Start = start, Length = i - start, Word = text.Substring(start, i - start), Status = (WordStatus)(-1) };
                    result.Words.Add(bn);
                    var bt = new Tok { Text = "[" + Spaces(Fold(inner)).Replace(" :", ":").Replace(": ", ":") + "]", Note = bn };
                    toks.Add(bt);
                    if (!closed) Mark(bt, WordStatus.Wrong, "the closing ] is missing");
                    continue;
                }
                if (c == '(')
                {
                    // (Azure, a mullet or): an inescutcheon's own arms, one token; parsed as arms of their own later
                    i++;
                    int depth = 0;
                    bool nestedParen = false;
                    while (i < text.Length && (text[i] != ')' || depth > 0))
                    {
                        if (text[i] == '(') { depth++; nestedParen = true; }
                        else if (text[i] == ')') depth--;
                        i++;
                    }
                    bool closed = i < text.Length;
                    if (closed) i++;
                    var pn = new WordNote { Start = start, Length = i - start, Word = text.Substring(start, i - start), Status = (WordStatus)(-1) };
                    result.Words.Add(pn);
                    var pt = new Tok
                    {
                        Text = "(arms)", Note = pn, AfterComma = comma,
                        Inner = text.Substring(start + 1, (closed ? i - 1 : i) - start - 1), InnerStart = start + 1,
                    };
                    comma = false;
                    toks.Add(pt);
                    if (!closed) Mark(pt, WordStatus.Wrong, "the closing ) is missing");
                    else if (nestedParen) Mark(pt, WordStatus.Wrong, "arms within arms within arms: an inescutcheon's arms can't hold another set in brackets");
                    continue;
                }
                if (IsQuote(c))
                {
                    // "bronze axe": a game item by its in-game name, one token whatever it contains.
                    // Its text keeps the quotes so it can never be mistaken for a heraldic word.
                    i++;
                    while (i < text.Length && !IsQuote(text[i])) i++;
                    bool closed = i < text.Length;
                    if (closed) i++;
                    string inner = text.Substring(start + 1, (closed ? i - 1 : i) - start - 1);
                    var qn = new WordNote { Start = start, Length = i - start, Word = text.Substring(start, i - start), Status = (WordStatus)(-1) };
                    result.Words.Add(qn);
                    var qt = new Tok { Text = "\"" + Spaces(Fold(inner)) + "\"", Note = qn };
                    toks.Add(qt);
                    if (!closed) Mark(qt, WordStatus.Wrong, "the closing quote is missing");
                    continue;
                }
                if (IsWordChar(c))
                {
                    while (i < text.Length && IsWordChar(text[i])) i++;
                }
                else
                {
                    if (c == ',' || c == ';') comma = true;
                    i++; // punctuation: one character, always fine
                    result.Words.Add(new WordNote { Start = start, Length = 1, Word = text.Substring(start, 1), Status = WordStatus.Correct });
                    continue;
                }
                string raw = text.Substring(start, i - start).Trim('\'', '-');
                if (raw.Length == 0) continue;
                var note = new WordNote { Start = start, Length = i - start, Word = text.Substring(start, i - start), Status = (WordStatus)(-1) };
                result.Words.Add(note);
                toks.Add(new Tok { Text = Fold(raw), Note = note, AfterComma = comma });
                comma = false;
            }
        }

        private static bool IsQuote(char c) => c == '"' || c == '\u201C' || c == '\u201D';

        private static bool IsBracketed(string t) => t != null && t.Length >= 2 && t[0] == '[';

        private static bool IsQuoted(string t) => t != null && t.Length >= 2 && t[0] == '"';

        private static bool IsGroup(Tok t) => t != null && t.Inner != null;

        private static string Spaces(string s) => string.Join(" ", s.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries));

        private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '-' || c == '\'' || c == '#' || c == '’';

        /// <summary>Lower case, accents removed ("contourné" = "contourne"), curly apostrophes straightened.</summary>
        private static string Fold(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s.ToLowerInvariant().Replace('’', '\'').Normalize(NormalizationForm.FormD))
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    sb.Append(c);
            return sb.ToString();
        }

        private bool AtEnd => pos >= toks.Count;
        private string Cur => pos < toks.Count ? toks[pos].Text : null;
        private string Peek(int k) => pos + k < toks.Count ? toks[pos + k].Text : null;
        private Tok CurTok => pos < toks.Count ? toks[pos] : null;

        private void Mark(Tok t, WordStatus s, string msg = null)
        {
            if (t == null) return;
            t.Note.Status = s;
            t.Note.Message = msg;
        }

        private Tok Take(WordStatus s = WordStatus.Correct, string msg = null)
        {
            var t = CurTok;
            Mark(t, s, msg);
            pos++;
            return t;
        }

        private void SkipFillers()
        {
            while (!AtEnd && Lexicon.Fillers.Contains(Cur) && !IsReference())
                Take();
        }

        // ------------------------------------------------------------------ top level

        private Blazon Run()
        {
            if (toks.Count > 0)
            {
                ParseTattered();
                result.Field = ParseField();
                while (!AtEnd)
                    ParseObject();
            }

            foreach (var o in awaitingTincture)
            {
                result.Messages.Add($"The {o.Kind.ToString().ToLowerInvariant()} needs a tincture.");
                result.Ordinaries.Remove(o);
            }

            foreach (var t in toks)
                if ((int)t.Note.Status == -1)
                    Mark(t, WordStatus.Wrong, "not understood here");
            return result;
        }

        /// <summary>"[slightly | badly] tattered," before the field: not blazon, this mod's own words (Hippo, 2026-10-14).</summary>
        private void ParseTattered()
        {
            if (nested)
            {
                // Tattering is about the whole cloth, not the arms on an inescutcheon
                if (Cur == "tattered" || ((Cur == "slightly" || Cur == "badly") && Peek(1) == "tattered"))
                {
                    if (Cur != "tattered") Take(WordStatus.Wrong, "tattering is for the whole banner: put it at the very start of the blazon");
                    Take(WordStatus.Wrong, "tattering is for the whole banner: put it at the very start of the blazon");
                }
                return;
            }
            const string Note = "Heraldry Mod's own word, not blazon: torn cloth on banners and tabards, worn paint on shields";
            if ((Cur == "slightly" || Cur == "badly") && Peek(1) == "tattered")
            {
                result.Tattered = Cur == "slightly" ? 1 : 3;
                Take(WordStatus.Correct, Note);
                Take(WordStatus.Correct, Note);
            }
            else if (Cur == "tattered")
            {
                result.Tattered = 2;
                Take(WordStatus.Correct, Note);
            }
        }

        // ------------------------------------------------------------------ field

        private Field ParseField()
        {
            while (!AtEnd)
            {
                SkipFillers();
                if (AtEnd) break;
                string w = Cur;

                if (w == "party" || w == "parted")
                {
                    Take();
                    continue; // "per" must follow
                }

                if (w == "per")
                    return ParsePartition();

                if (w == "quarterly" || w == "quartered")
                {
                    var q = Take(w == "quarterly" ? WordStatus.Correct : WordStatus.Passable,
                        w == "quarterly" ? null : "the heraldic term is 'quarterly'");
                    if (IsQuarteringOfArms())
                    {
                        Mark(q, WordStatus.Unsupported, "quartering separate arms (1st and 4th ...) isn't supported yet");
                        while (!AtEnd) Take(WordStatus.Unsupported);
                        return null;
                    }
                    return TwoTinctureField(new Field { Partition = PartitionKind.Quarterly, Line = TryLine() }, q);
                }

                if (Lexicon.Variations.TryGetValue(w, out var v))
                {
                    var vt = Take(v.PassableNote == null ? WordStatus.Correct : WordStatus.Passable, v.PassableNote);
                    var field = new Field { Variation = v.Kind, Count = v.DefaultCount };
                    if (v.Kind == VariationKind.Bendy && Cur == "sinister")
                    {
                        Take();
                        field.Variation = VariationKind.BendySinister;
                    }
                    field.Line = TryLine();
                    if (Cur == "of" && Peek(1) != null && (Lexicon.Numbers.ContainsKey(Peek(1)) || IsDigits(Peek(1))))
                    {
                        Take();
                        var nt = CurTok;
                        int n = TakeNumber();
                        if (v.Kind == VariationKind.Chequy || v.Kind == VariationKind.Lozengy)
                            Mark(nt, WordStatus.Passable, "chequy and lozengy aren't counted; the number is ignored");
                        else
                        {
                            // Out of range: say so, but draw the nearest allowed count so the result still looks intended
                            int c = Math.Max(2, Math.Min(16, n));
                            if (v.Kind == VariationKind.Gyronny && c % 2 == 1) c++;
                            if (c != n)
                                Mark(nt, WordStatus.Wrong, v.Kind == VariationKind.Gyronny && n >= 2 && n <= 16
                                    ? $"gyronny needs an even number of pieces; drawn as {c}"
                                    : $"between two and sixteen pieces; drawn as {c}");
                            field.Count = c;
                        }
                    }
                    else if (Cur == "of" && Peek(1) != null && !Lexicon.Tinctures.ContainsKey(Peek(1)))
                    {
                        Take();
                        Take(WordStatus.Wrong, "expected a number of pieces, e.g. 'of eight'");
                    }
                    if (field.Line == LineKind.Straight) field.Line = TryLine();
                    return TwoTinctureField(field, vt);
                }

                if (Lexicon.KnownWrong.TryGetValue(w, out var why) && why != null)
                {
                    Take(WordStatus.Wrong, why);
                    continue;
                }

                var before = CurTok;
                if (TryTincture(out var tinc, allowProper: false, allowCounterchanged: false))
                {
                    var f = new Field();
                    f.Tinctures.Add(tinc);
                    return f;
                }
                if (pos > 0 && CurTok != before) continue; // TryTincture consumed a bad word

                if (StartsObject())
                {
                    result.Messages.Add("A blazon starts with the field, e.g. 'Azure, a bend or'.");
                    Mark(CurTok, WordStatus.Wrong, "start with the field's tincture, e.g. 'Azure, ...'");
                    return null;
                }

                MarkUnknown(Take(WordStatus.Wrong));
            }
            return null;
        }

        private Field ParsePartition()
        {
            var per = Take();
            var field = new Field();
            if (Cur == "bend")
            {
                Take();
                field.Partition = PartitionKind.Bend;
                if (Cur == "sinister") { Take(); field.Partition = PartitionKind.BendSinister; }
            }
            else if (Cur != null && Lexicon.PartitionWords.TryGetValue(Cur, out var kind))
            {
                Take();
                field.Partition = kind;
            }
            else if (Cur == "pall")
            {
                Take(WordStatus.Unsupported, "per pall (three tinctures) isn't supported yet");
                while (!AtEnd && !StartsObject()) Take(WordStatus.Unsupported);
                return null;
            }
            else
            {
                Mark(per, WordStatus.Wrong, "per what? pale, fess, bend, bend sinister, chevron, saltire or cross");
                field.Partition = PartitionKind.Pale;
            }
            field.Line = TryLine();
            return TwoTinctureField(field, per);
        }

        private Field TwoTinctureField(Field field, Tok owner)
        {
            SkipFillers();
            if (!TryTincture(out var a, false, false))
            {
                Mark(owner, WordStatus.Wrong, "needs two tinctures, e.g. 'azure and or'");
                return field;
            }
            field.Tinctures.Add(a);
            SkipFillers();
            if (Cur == "and") Take();
            if (!TryTincture(out var b, false, false))
            {
                Mark(owner, WordStatus.Wrong, "needs a second tincture");
                field.Tinctures.Add(a);
                return field;
            }
            field.Tinctures.Add(b);
            return field;
        }

        private bool IsQuarteringOfArms()
        {
            string w = Cur;
            return w != null && (Lexicon.Ordinals.ContainsKey(w) || IsDigits(w) || w == "i" || w == "1st");
        }

        // ------------------------------------------------------------------ ordinaries and charges

        private bool StartsObject()
        {
            string w = Cur;
            if (w == null) return false;
            if (Lexicon.Ordinaries.ContainsKey(w) || Lexicon.Charges.ContainsKey(w) || IsQuoted(w) || IsBracketed(w)) return true;
            if (w == "on" || w == "between") return true;
            if ((Lexicon.Numbers.ContainsKey(w) || IsDigits(w)) && Peek(1) != null &&
                (Lexicon.Ordinaries.ContainsKey(Peek(1)) || Lexicon.Charges.ContainsKey(Peek(1))))
                return true;
            return false;
        }

        private void ParseObject()
        {
            SkipFillers();
            if (AtEnd) return;
            string w = Cur;

            if (w == "and") { Take(); return; }

            if (IsGroup(CurTok))
            {
                if (CurTok.Note.Status != WordStatus.Wrong)
                    Take(WordStatus.Wrong, "brackets ( ) hold an inescutcheon's own arms: 'an inescutcheon of (Azure, a mullet or)'");
                else pos++;
                return;
            }

            // "Azure, semé of mullets or" / "Gules, billetty or" (a comma between): the field, or what was just named,
            // is strewn with the charge
            if (IsSemeStart())
            {
                if (lastObject is Ordinary so && so.Tincture != null && !IsPlainArms(so))
                    so.Tincture = ParseSeme(so.Tincture, true);
                else if (lastObject is Charge sc && sc.Tincture != null && sc.Tincture.Kind != TinctureKind.Proper && sc.Tincture.Kind != TinctureKind.Seme)
                    sc.Tincture = ParseSeme(sc.Tincture, true);
                else if (lastObject == null && result.Field != null && result.Field.Tinctures.Count > 0 &&
                         result.Field.Tinctures.TrueForAll(t => t != null && t.Kind != TinctureKind.Seme))
                    SemeField();
                else
                {
                    Take(WordStatus.Wrong, "semé: nothing to strew it on here");
                    SkipSemeRest();
                }
                return;
            }

            if (w == "on" || (w == "charged" && Peek(1) == "with"))
            {
                var onTok = Take();
                object host;
                if (w == "charged")
                {
                    Take();
                    host = result.Ordinaries.Count > 0 ? result.Ordinaries[result.Ordinaries.Count - 1] : null;
                    if (host == null) Mark(onTok, WordStatus.Wrong, "charged? 'charged with' follows an ordinary, e.g. 'a chief azure charged with three mullets or'");
                }
                else if (Cur == "the" && Peek(1) != null && Lexicon.Ordinaries.TryGetValue(Peek(1), out var named) &&
                         result.Ordinaries.Exists(o => o.Kind == named.Kind))
                {
                    // "on the chief ...": the one already described
                    Take();
                    Take();
                    host = result.Ordinaries.FindLast(o => o.Kind == named.Kind);
                }
                else
                {
                    SkipFillers();
                    host = ParseOrdinaryOrCharge();
                }
                if (host is Ordinary armed && armed.Arms != null)
                    Mark(onTok, WordStatus.Wrong, "this inescutcheon has arms of its own: put its charges inside the brackets");
                else if (host is Ordinary ord)
                {
                    SkipFillers();
                    if (!AtEnd && Cur != "and")
                    {
                        var c = ParseOrdinaryOrCharge();
                        if (c is Ordinary inner && inner != ord)
                        {
                            if (ord.Kind == OrdinaryKind.Canton || ord.Kind == OrdinaryKind.Quarter || ord.Kind == OrdinaryKind.Inescutcheon)
                            {
                                // "a canton argent charged with a cross gules": the cross is drawn within the canton, as
                                // if the canton were a little field of its own (2026-12-14)
                                result.Ordinaries.Remove(inner);
                                if (ord.Arms == null)
                                    ord.Arms = new Blazon { Text = "", Field = new Field { Tinctures = { ord.Tincture } } };
                                ord.Arms.Ordinaries.Add(inner);
                                lastObject = ord;
                            }
                            else
                                Mark(onTok, WordStatus.Unsupported, $"an ordinary on a {ord.Kind.ToString().ToLowerInvariant()} isn't drawn on it yet; drawn on the field (on a canton, quarter or inescutcheon it works)");
                        }
                        else if (c is Charge ch)
                        {
                            result.Charges.Remove(ch);
                            ch.Placement = Placement.On;
                            ch.Host = ord;
                            ord.Charges.Add(ch);
                            if (ord.Kind == OrdinaryKind.Bordure && ch.Drawable && ch.Count < 4)
                                Mark(onTok, WordStatus.Passable, "charges on a bordure usually come in eights; drawn spaced around it");
                        }
                    }
                    else Mark(onTok, WordStatus.Wrong, "on the " + ord.Kind.ToString().ToLowerInvariant() + ", what?");
                }
                else if (host is Charge)
                    Mark(onTok, WordStatus.Unsupported, "charges on charges aren't supported yet; drawn separately");
                lastCharge = null;
                return;
            }

            if (w == "between")
            {
                var betweenTok = Take();
                Ordinary host = result.Ordinaries.Count > 0 ? result.Ordinaries[result.Ordinaries.Count - 1] : null;
                if (host == null)
                    Mark(betweenTok, WordStatus.Wrong, "between what? 'between' follows an ordinary, e.g. 'a chevron between three mullets'");
                else if (host.Kind == OrdinaryKind.Chief || host.Kind == OrdinaryKind.Bordure)
                    Mark(betweenTok, WordStatus.Wrong, $"nothing can be between a {host.Kind.ToString().ToLowerInvariant()}; just list the charges");
                SkipFillers();
                if (ParseOrdinaryOrCharge() is Charge c && host != null)
                {
                    c.Placement = Placement.Between;
                    c.Host = host;
                }
                return;
            }

            if (w == "in" && IsQuartersStart())
            {
                // "in the first and fourth quarters a mullet": the charge in each quarter named
                bool forNext = Take().AfterComma;
                if (Cur == "the") Take();
                var quarters = new List<int>();
                while (!AtEnd)
                {
                    if (Lexicon.Ordinals.TryGetValue(Cur, out int q) && q >= 1 && q <= 4) { quarters.Add(q); Take(); continue; }
                    if (Cur == "and" || Cur == "the") { Take(); continue; }
                    break;
                }
                if (Cur == "quarter" || Cur == "quarters") Take();
                if (quarters.Count == 0) return;
                if (lastCharge != null && lastCharge.Placement == Placement.None && !(forNext && !AtEnd))
                {
                    lastCharge.Placement = Placement.Quarters;
                    lastCharge.Quarters = quarters.ToArray();
                }
                else
                {
                    pendingPlacement = Placement.Quarters;
                    pendingQuarters = quarters.ToArray();
                }
                return;
            }

            if (w == "in" && Peek(1) != null && (IsPlacementWord(Peek(1)) || IsPointStart(Peek(1), Peek(2))))
            {
                // "a mullet in dexter chief" places the mullet; ", in dexter chief a mullet" places what follows
                bool forNext = Take().AfterComma;
                if (Cur == "the") Take();
                var placeTok = Take();
                var place = PointFor(placeTok) ?? PlacementFor(placeTok.Text);
                if (place == Placement.Bend && Cur == "sinister")
                {
                    Take();
                    place = Placement.BendSinister;
                }
                if (place == Placement.None)
                    Mark(placeTok, WordStatus.Unsupported, $"'in {placeTok.Text}' isn't drawn yet; the charges keep their usual arrangement");
                if (lastCharge != null && lastCharge.Placement == Placement.None && !(forNext && !AtEnd))
                    lastCharge.Placement = place;
                else
                    pendingPlacement = place;
                return;
            }

            // "over all" / "overall": what it follows ("a bend gules over all"), or with an object after it what comes
            // next ("..., over all a bend gules"), lies on top of everything else. For an ordinary that changes the
            // drawing (on top of the charges, and the charges ignore it); a charge is laid over the ordinaries anyway.
            if (w == "overall" || (w == "over" && Peek(1) == "all"))
            {
                var overTok = Take();
                if (w == "over") Take();
                bool commaNext = CurTok != null && CurTok.AfterComma; // "a bend over all, three mullets": belongs to the bend
                SkipFillers();
                if (!AtEnd && !commaNext && StartsObject()) pendingOverAll = true;
                else if (lastObject is Ordinary prev) prev.OverAll = true;
                else if (lastObject == null) Mark(overTok, WordStatus.Wrong, "over all what? e.g. '..., a bend gules over all'");
                return;
            }

            // "Argent, fretty gules" (a comma between): the field, or what was just named, is fretty
            if (w == "fretty" || w == "fretted")
            {
                var ft = Take();
                if (!TryTinctureCore(out var fret, false, false)) { Mark(ft, WordStatus.Wrong, "fretty with what? e.g. 'fretty gules'"); return; }
                if (lastObject is Ordinary lo && lo.Tincture != null) lo.Tincture = MakeFretty(lo.Tincture, fret, true);
                else if (lastObject is Charge lc && lc.Tincture != null && lc.Tincture.Kind != TinctureKind.Proper) lc.Tincture = MakeFretty(lc.Tincture, fret, true);
                else if (lastObject == null && result.Field != null && result.Field.Tinctures.Count > 0)
                    for (int i = 0; i < result.Field.Tinctures.Count; i++)
                        result.Field.Tinctures[i] = MakeFretty(result.Field.Tinctures[i], fret, false);
                else Mark(ft, WordStatus.Wrong, "fretty: nothing to cover here");
                return;
            }

            if (w == "counterchanged" || w == "cotised")
            {
                Take(WordStatus.Unsupported, $"'{w}' here isn't supported yet");
                return;
            }

            if (Lexicon.KnownWrong.TryGetValue(w, out var why) && why != null)
            {
                Take(WordStatus.Wrong, why);
                return;
            }

            ParseOrdinaryOrCharge();
        }

        private int[] pendingQuarters;
        /// <summary>The ordinary or charge just finished, for a following "over all".</summary>
        private object lastObject;
        /// <summary>"over all" came before the object it's about.</summary>
        private bool pendingOverAll;

        /// <summary>Records a finished ordinary (an earlier "over all" applies to it).</summary>
        private void Finished(Ordinary o)
        {
            if (pendingOverAll) { o.OverAll = true; pendingOverAll = false; }
            lastObject = o;
        }

        /// <summary>"in the first [and fourth] quarter[s]".</summary>
        private bool IsQuartersStart()
        {
            int k = 1;
            if (Peek(k) == "the") k++;
            if (Peek(k) == null || !Lexicon.Ordinals.TryGetValue(Peek(k), out int q) || q < 1 || q > 4) return false;
            for (int j = k + 1; j < k + 8 && Peek(j) != null; j++)
                if (Peek(j) == "quarter" || Peek(j) == "quarters") return true;
            return false;
        }

        /// <summary>"in [the] dexter chief", "in sinister", "in fess point", "in honour point"...</summary>
        private static bool IsPointStart(string w, string next) =>
            w == "dexter" || w == "sinister" || w == "middle" || w == "honour" || w == "honor" || w == "nombril" ||
            (w == "the" && next != null && (IsPlacementWord(next) || IsPointStart(next, null))) ||
            ((w == "fess" || w == "fesse") && next == "point");

        /// <summary>A point of the shield starting with this word (more words are taken as needed), or null.</summary>
        private Placement? PointFor(Tok first)
        {
            switch (first.Text)
            {
                case "dexter":
                case "sinister":
                {
                    bool dexter = first.Text == "dexter";
                    if (Cur == "chief") { Take(); return dexter ? Placement.DexterChief : Placement.SinisterChief; }
                    if (Cur == "base") { Take(); return dexter ? Placement.DexterBase : Placement.SinisterBase; }
                    if (Cur == "flank" || Cur == "side") Take();
                    return dexter ? Placement.DexterFlank : Placement.SinisterFlank;
                }
                case "middle":
                    if (Cur == "chief") { Take(); return Placement.MiddleChief; }
                    if (Cur == "base") { Take(); return Placement.MiddleBase; }
                    return Placement.FessPoint;
                case "honour":
                case "honor":
                    if (Cur == "point") Take();
                    return Placement.HonourPoint;
                case "nombril":
                    if (Cur == "point") Take();
                    return Placement.NombrilPoint;
                case "fess":
                case "fesse":
                    if (Cur != "point") return null;
                    Take();
                    return Placement.FessPoint;
            }
            return null;
        }

        private static bool IsPlacementWord(string w) =>
            w == "chief" || w == "base" || w == "fess" || w == "pale" || w == "bend" || w == "saltire" ||
            w == "cross" || w == "orle" || w == "pile" || w == "chevron" || w == "fesse";

        private static Placement PlacementFor(string w)
        {
            switch (w)
            {
                case "chief": return Placement.Chief;
                case "base": return Placement.Base;
                case "fess": case "fesse": return Placement.Fess;
                case "pale": return Placement.Pale;
                case "bend": return Placement.Bend;
                case "saltire": return Placement.Saltire;
                case "cross": return Placement.Cross;
                case "orle": return Placement.Orle;
                default: return Placement.None; // pile, chevron: not drawn yet
            }
        }

        /// <summary>Parses "[count] noun [line|attitudes] tincture [details]". Returns an Ordinary, a Charge, or null.</summary>
        private Tincture earlyTincture;

        private object ParseOrdinaryOrCharge()
        {
            earlyTincture = null;
            Tok countTok = null;
            int count = 1;
            bool hadCount = false;
            if (Cur != null && (Lexicon.Numbers.ContainsKey(Cur) || IsDigits(Cur)))
            {
                countTok = CurTok;
                count = TakeNumber();
                hadCount = countTok.Text != "a" && countTok.Text != "an";
            }

            if (AtEnd)
            {
                Mark(countTok, WordStatus.Wrong, "a number of what?");
                return null;
            }

            string w = Cur;

            // A game item in quotes: "a \"bronze axe\" or"
            if (IsQuoted(w))
                return QuotedItem(countTok, count);

            // A charge from a charge pack: "three [wolves] rampant sable"
            if (IsBracketed(w))
                return PackCharge(countTok, count);

            // Plain-English order: "a gold bend". Blazon puts the tincture after; accept it but say so.
            Tincture early = null;
            if ((Lexicon.Tinctures.ContainsKey(w) || (w.Length == 7 && w[0] == '#')) && Peek(1) != null &&
                (Lexicon.Ordinaries.ContainsKey(Peek(1)) || Lexicon.Charges.ContainsKey(Peek(1))))
            {
                var tt = CurTok;
                TryTincture(out early, false, false);
                Mark(tt, WordStatus.Wrong, $"in blazon the tincture comes after: 'a {Peek(0)} {(early != null ? early.Name : w)}'");
                w = Cur;
                earlyTincture = early;
            }

            // "a sinister canton", "a sinister quarter": in sinister chief
            bool sinisterFirst = false;
            if (w == "sinister" && (Peek(1) == "canton" || Peek(1) == "quarter"))
            {
                Take();
                sinisterFirst = true;
                w = Cur;
            }

            // "cross crosslet", "cross moline": a cross-shaped charge, not the ordinary
            if ((w == "cross" || w == "crosses") && Peek(1) != null && Lexicon.CrossCharges.Contains(Peek(1)))
            {
                var c = new Charge { Count = count, Noun = Lexicon.CrossName(Peek(1)) };
                c.Drawable = Lexicon.DrawnCharges.Contains(c.Noun);
                var crossTok = Take(c.Drawable ? WordStatus.Correct : WordStatus.NotDrawnYet, c.Drawable ? null : NeedsArt);
                Take(c.Drawable ? WordStatus.Correct : WordStatus.NotDrawnYet);
                if (count > 1 && w == "cross")
                    Mark(crossTok, WordStatus.Passable, "use the plural for more than one: 'crosses " + toks[pos - 1].Text + "'");
                if (Cur == "fitchy" || Cur == "fitchee")
                    Take(WordStatus.NotDrawnYet, "the pointed foot isn't drawn yet; drawn as a plain " + c.Noun);
                return FinishCharge(c, null);
            }

            if (Lexicon.Ordinaries.TryGetValue(w, out var oe) && !(count > 1 && (w == "saltire" || w == "cross")))
            {
                return FinishOrdinary(oe, countTok, count, hadCount, sinisterFirst);
            }

            // Possessive heads: "a stag's head caboshed"
            if ((w.EndsWith("'s") || w.EndsWith("s'")) && (Peek(1) == "head" || Peek(1) == "heads"))
            {
                string animal = w.Substring(0, w.Length - 2); // "stag's" and "stags'" both lose two characters
                var c = new Charge { Count = count, Noun = animal + "'s head" };
                SetHeadArt(c, w.EndsWith("s'") ? animal + "s" : animal, animal);
                Take(c.Drawable ? WordStatus.Correct : WordStatus.NotDrawnYet, c.Drawable ? null : NeedsArt);
                Take(c.Drawable ? WordStatus.Correct : WordStatus.NotDrawnYet);
                return FinishCharge(c, null);
            }

            // Plural heads whose animal isn't a charge noun of its own: "three greydwarfs' heads", "two loxes' heads"
            // (the apostrophe is trimmed off, so it arrives as "greydwarfs heads")
            if (!Lexicon.Charges.ContainsKey(w) && Lexicon.HeadIcons.ContainsKey(w) && (Peek(1) == "head" || Peek(1) == "heads"))
            {
                string animal = w;
                if (w.EndsWith("es") && Lexicon.HeadIcons.ContainsKey(w.Substring(0, w.Length - 2))) animal = w.Substring(0, w.Length - 2);
                else if (w.EndsWith("s") && Lexicon.HeadIcons.ContainsKey(w.Substring(0, w.Length - 1))) animal = w.Substring(0, w.Length - 1);
                var c = new Charge { Count = count, Noun = animal + "'s head" };
                SetHeadArt(c, w, animal);
                Take(c.Drawable ? WordStatus.Correct : WordStatus.NotDrawnYet, c.Drawable ? null : NeedsArt);
                Take(c.Drawable ? WordStatus.Correct : WordStatus.NotDrawnYet);
                return FinishCharge(c, null);
            }

            if (Lexicon.Charges.TryGetValue(w, out var ce) || (count > 1 && (w == "saltire" || w == "cross")))
            {
                if (ce == null) ce = new Lexicon.ChargeEntry { Singular = w };
                Lexicon.NounIcons.TryGetValue(ce.Singular, out string art);
                bool drawable = Lexicon.DrawnCharges.Contains(ce.Singular) || art != null;
                var nounTok = Take(drawable ? WordStatus.Correct : WordStatus.NotDrawnYet, drawable ? null : NeedsArt);
                if (ce.PassableNote != null)
                    Mark(nounTok, WordStatus.Passable, ce.PassableNote);
                else if (count > 1 && !ce.Plural && Lexicon.Charges.ContainsKey(w))
                    Mark(nounTok, WordStatus.Passable, "use the plural for more than one");
                else if (count == 1 && ce.Plural && countTok != null)
                    Mark(nounTok, WordStatus.Passable, "use the singular for one");
                if (count > 20)
                {
                    Mark(countTok, WordStatus.Wrong, "at most twenty");
                    count = 20;
                }
                var c = new Charge { Count = count, Noun = ce.Singular, Drawable = drawable, ArtKey = art };
                if (Cur == "head" || Cur == "heads") // "three stags' heads" (the apostrophe is trimmed off)
                {
                    c.Noun += "'s head";
                    SetHeadArt(c, w, ce.Singular);
                    Take(c.Drawable ? WordStatus.Correct : WordStatus.NotDrawnYet);
                    Mark(nounTok, c.Drawable ? WordStatus.Correct : WordStatus.NotDrawnYet, c.Drawable ? null : NeedsArt);
                }
                if (w == "rune" && Cur != null && !Lexicon.Tinctures.ContainsKey(Cur))
                    c.Noun = "rune " + Take(WordStatus.NotDrawnYet).Text; // "a rune Algiz sable"
                return FinishCharge(c, ce.ImpliedTincture);
            }

            if (Lexicon.Tinctures.ContainsKey(w))
            {
                Take(WordStatus.Wrong, "a tincture here has nothing to colour; did you mean 'and'?");
                return null;
            }

            // A trophy by its internal name without quotes still works, but quotes are the way to name game items
            if (w.Length > 6 && w.StartsWith("trophy") && IsLetters(w))
            {
                string asWritten = CurTok.Note.Word;
                Take(WordStatus.Passable, $"write game items in quotes: \"{asWritten}\"");
                var c = new Charge { Count = Math.Min(count, 20), Noun = w, ArtKey = w, Drawable = true };
                return FinishCharge(c, null);
            }

            // Unknown noun
            var bad = Take(WordStatus.Wrong);
            MarkUnknown(bad, countTok != null);
            Mark(countTok, WordStatus.Correct);
            // Skip what belongs to it (attitudes, tincture) so they aren't reported as more errors
            while (!AtEnd && (Lexicon.Attitudes.Contains(Cur) || Lexicon.ChargeDetails.Contains(Cur))) Take();
            if (Cur != null && Lexicon.Tinctures.ContainsKey(Cur)) Take();
            return null;
        }

        /// <summary>
        ///     A pack charge. Its attitudes pick the drawing ("[wolf] rampant" vs "[wolf] passant"), so the name is
        ///     resolved after they're read. Unknown names are marked, and still drawn as the fallback roundel so
        ///     players without the pack see that something belongs there.
        /// </summary>
        private Charge PackCharge(Tok countTok, int count)
        {
            var tok = CurTok;
            string name = tok.Text.Substring(1, tok.Text.Length - 2);
            pos++;
            int index = packCount++;
            if (tok.Note.Status == WordStatus.Wrong) return null; // unclosed bracket, already explained
            if (name.Length == 0)
            {
                Mark(tok, WordStatus.Wrong, "empty brackets: put a pack charge's name inside, e.g. [wolf]");
                return null;
            }
            if (count > 20)
            {
                Mark(countTok, WordStatus.Wrong, "at most twenty");
                count = 20;
            }
            Mark(tok, WordStatus.Correct);
            if (trusted && name.StartsWith("logo:"))
            {
                // A game logo (secret codes only): drawn from the player's own game files
                var logo = new Charge { Count = count, Noun = name, ArtKey = name, Drawable = true };
                attitudeToks.Clear();
                return FinishCharge(logo, null);
            }
            var c = new Charge { Count = count, Noun = name, PackName = name, Drawable = true, PackIndex = index };
            attitudeToks.Clear();
            FinishCharge(c, null);

            var packs = Lexicon.Packs;
            string unmatched = null;
            // The exact picture named in the hidden tail (whoever painted it), else whatever has this name here
            string hash = index < tail.Length && tail[index].Length > 0 ? tail[index] : null;
            if (hash != null)
            {
                foreach (var at in attitudeToks)
                    if (!Lexicon.IsFlip(at.Text)) Mark(at, WordStatus.Correct);
            }
            else hash = packs?.Resolve(name, c.Attitudes, out unmatched);
            c.Hash = hash;
            c.ArtKey = hash != null ? ChargeBundle.ArtKey(hash) : null;
            if (hash != null && packs != null && !packs.Has(hash))
                Mark(tok, WordStatus.NotDrawnYet, $"you haven't got this [{name}] picture yet: the radial menu's Heraldry page fetches it ('heraldry_get' in the console, F5)");
            if (hash != null && index < tail.Length && tail[index].Length > 0) return c;
            if (c.ArtKey == null)
            {
                string s = packs?.Suggest(name);
                Mark(tok, WordStatus.Wrong, s != null
                    ? $"no charge [{name}] among your charges or the server's: did you mean [{s}]?"
                    : $"no charge [{name}] among your charges or the server's; shown as a placeholder roundel");
                return c;
            }
            foreach (var at in attitudeToks)
                if (at.Text == unmatched)
                    Mark(at, WordStatus.NotDrawnYet, $"no {unmatched} drawing of [{name}] in your packs; using the one there is");
                else if (!Lexicon.IsFlip(at.Text))
                    Mark(at, WordStatus.Correct);
            return c;
        }

        private readonly List<Tok> attitudeToks = new List<Tok>();

        /// <summary>What a picture charge's mask adds: disarmed (no claws), morné (no claws or tongue), plain (no mask).</summary>
        private bool TryMaskWord(Charge c)
        {
            if (Cur != "disarmed" && Cur != "morne" && Cur != "plain") return false;
            var mt = Take();
            if (c.ArtKey == null && c.PackName == null)
                Mark(mt, WordStatus.Passable, $"'{mt.Text}' only changes picture charges; a {c.Noun} has no claws or tongue to leave off");
            else c.Mask = mt.Text == "disarmed" ? MaskMode.Disarmed : mt.Text == "morne" ? MaskMode.Morne : MaskMode.Plain;
            return true;
        }

        /// <summary>A quoted game item: checked against the game's items when a world is loaded.</summary>
        private Charge QuotedItem(Tok countTok, int count)
        {
            var tok = CurTok;
            string name = tok.Text.Substring(1, tok.Text.Length - 2);
            pos++;
            if (tok.Note.Status == WordStatus.Wrong) return null; // unclosed quote, already explained
            if (name.Length == 0)
            {
                Mark(tok, WordStatus.Wrong, "empty quotes: put a game item's name inside, e.g. \"wood\"");
                return null;
            }
            string key = "item:" + name;
            var items = Lexicon.GameItems;
            if (items != null && items.Ready)
            {
                key = items.Find(name);
                if (key == null)
                {
                    string s = items.Suggest(name);
                    Mark(tok, WordStatus.Wrong, s != null
                        ? $"no game item called \"{name}\": did you mean \"{s}\"?"
                        : $"no game item called \"{name}\" (use the name its tooltip shows)");
                    return null;
                }
            }
            Mark(tok, WordStatus.Correct);
            if (count > 20)
            {
                Mark(countTok, WordStatus.Wrong, "at most twenty");
                count = 20;
            }
            return FinishCharge(new Charge { Count = count, Noun = name, ArtKey = key, Drawable = true }, null);
        }

        /// <summary>"a wolf's head": the trophy icon for that animal, if there is one.</summary>
        private static void SetHeadArt(Charge c, string asTyped, string singular)
        {
            if (Lexicon.HeadIcons.TryGetValue(asTyped, out var key) || Lexicon.HeadIcons.TryGetValue(singular, out key))
            {
                c.ArtKey = key;
                c.Drawable = true;
            }
            else c.Drawable = false;
        }

        private static bool IsLetters(string s)
        {
            foreach (char ch in s) if (ch < 'a' || ch > 'z') return false;
            return true;
        }

        private Ordinary FinishOrdinary(Lexicon.OrdinaryEntry oe, Tok countTok, int count, bool hadCount, bool sinisterFirst = false)
        {
            lastCharge = null;
            var nounTok = Take(oe.PassableNote == null ? WordStatus.Correct : WordStatus.Passable, oe.PassableNote);
            var o = new Ordinary { Kind = oe.Kind, Count = count, Diminutive = oe.Diminutive, Sinister = sinisterFirst };

            if (oe.Plural && !hadCount)
            {
                Mark(nounTok, WordStatus.Passable, "say how many, e.g. 'two " + nounTok.Text + "'");
                o.Count = 2;
            }
            else if (oe.SingleOnly && count > 1)
            {
                Mark(countTok, WordStatus.Wrong, "there can only be one " + nounTok.Text);
                o.Count = 1;
            }
            else if (!oe.Plural && count > 1)
            {
                Mark(nounTok, WordStatus.Passable, "use the plural for more than one");
                o.Diminutive = true;
            }
            if (o.Kind == OrdinaryKind.Pile && o.Count > 3)
            {
                Mark(countTok, WordStatus.Wrong, "at most three piles; drawn as three");
                o.Count = 3;
            }
            else if (o.Count > 9)
            {
                Mark(countTok, WordStatus.Wrong, "at most nine; drawn as nine");
                o.Count = 9;
            }

            if ((o.Kind == OrdinaryKind.Bend) && Cur == "sinister")
            {
                Take();
                o.Kind = OrdinaryKind.BendSinister;
            }
            if ((o.Kind == OrdinaryKind.Canton || o.Kind == OrdinaryKind.Quarter) && Cur == "sinister")
            {
                Take();
                o.Sinister = true;
            }
            if (o.Kind == OrdinaryKind.Label)
            {
                o.OverAll = true; // a label lies over everything, and the charges don't make room for it
                if (Cur == "of" && Peek(2) != null && (Peek(2) == "points" || Peek(2) == "point") &&
                    (Lexicon.Numbers.ContainsKey(Peek(1)) || IsDigits(Peek(1))))
                {
                    Take();
                    var pointsTok = CurTok;
                    int pts = TakeNumber();
                    Take();
                    if (pts < 3 || pts > 5) Mark(pointsTok, WordStatus.Wrong, "a label has three to five points; drawn with three");
                    else o.Points = pts;
                }
            }
            if (o.Kind == OrdinaryKind.Inescutcheon)
            {
                if (Cur == "of" && (Peek(1) == "pretence" || Peek(1) == "pretense"))
                {
                    Take(WordStatus.Correct, "an escutcheon of pretence: drawn like any inescutcheon");
                    Take(WordStatus.Correct, "an escutcheon of pretence: drawn like any inescutcheon");
                }
                if (Cur == "of" && IsGroup(CurTokAt(1)))
                {
                    Take();
                    if (ParseInescutcheonArms(o))
                    {
                        result.Ordinaries.Add(o);
                        Finished(o);
                    }
                    return o;
                }
                if (IsGroup(CurTok))
                {
                    Mark(CurTok, WordStatus.Wrong, "write 'of' before the arms: 'an inescutcheon of (Azure, a mullet or)'");
                    pos++;
                    return o;
                }
            }
            var lineTok = CurTok;
            o.Line = TryLine();
            if (o.Line != LineKind.Straight && (o.Kind == OrdinaryKind.Inescutcheon || o.Kind == OrdinaryKind.Label))
            {
                Mark(lineTok, WordStatus.NotDrawnYet, $"lines on a {nounTok.Text} aren't drawn; drawn plain");
                o.Line = LineKind.Straight;
            }
            if (o.Kind == OrdinaryKind.Bend && o.Line == LineKind.Straight && Cur == "sinister")
            {
                Take();
                o.Kind = OrdinaryKind.BendSinister;
            }

            ParseStyle(o.Style, beforeTincture: true);
            SkipFillers();
            if (earlyTincture != null)
            {
                o.Tincture = earlyTincture;
                ParseStyle(o.Style, beforeTincture: false);
                OrdinaryInscription(o);
                result.Ordinaries.Add(o);
                Finished(o);
                return o;
            }
            if (!TryTincture(out var t, allowProper: false, allowCounterchanged: true))
            {
                if (Cur == "between")
                {
                    // "a chevron between three mullets argent": the last tincture covers both
                    awaitingTincture.Add(o);
                    result.Ordinaries.Add(o);
                    Finished(o);
                    return o;
                }
                Mark(nounTok, WordStatus.Wrong, "needs a tincture, e.g. 'a " + nounTok.Text + " or'");
                return o;
            }
            o.Tincture = t;
            ParseStyle(o.Style, beforeTincture: false);
            OrdinaryInscription(o);
            if (Cur == "for" && Peek(1) == "difference")
            {
                // "a label argent for difference": a label is a mark of cadency anyway
                Take(WordStatus.Correct, "a mark of cadency");
                Take(WordStatus.Correct, "a mark of cadency");
                if (o.Kind != OrdinaryKind.Label)
                    Mark(toks[pos - 2], WordStatus.Wrong, "only a label or a small charge (a crescent, a mullet…) is borne for difference");
            }
            result.Ordinaries.Add(o);
            Finished(o);
            return o;
        }

        private Tok CurTokAt(int k) => pos + k < toks.Count ? toks[pos + k] : null;

        /// <summary>An inescutcheon carrying whole arms: its tincture belongs to the arms inside, not to semé or fretty.</summary>
        private static bool IsPlainArms(Ordinary o) => o.Arms != null;

        /// <summary>
        ///     "of (Azure, a mullet or)": the arms inside the parentheses, parsed as a blazon of their own. Their words
        ///     take the place of the bracket token in the editor's notes, so every word inside is checked and underlined
        ///     like the rest.
        /// </summary>
        private bool ParseInescutcheonArms(Ordinary o)
        {
            var g = CurTok;
            pos++;
            if (g.Note.Status == WordStatus.Wrong) return false; // unclosed or nested brackets, already explained
            if (nested)
            {
                Mark(g, WordStatus.Wrong, "an inescutcheon's arms can't hold another inescutcheon with arms of its own");
                return false;
            }
            if (g.Inner.Trim().Length == 0)
            {
                Mark(g, WordStatus.Wrong, "empty brackets: put the inescutcheon's arms inside, e.g. (Azure, a mullet or)");
                return false;
            }
            var inner = new BlazonParser(g.Inner, trusted, tail, packCount);
            var arms = inner.Run();
            packCount = inner.packCount;

            // The bracket token becomes "(" and ")" with the inner words between, shifted to where they are in the text
            int at = result.Words.IndexOf(g.Note);
            var close = new WordNote { Start = g.Note.Start + g.Note.Length - 1, Length = 1, Word = ")", Status = WordStatus.Correct };
            bool closed = g.Note.Word.EndsWith(")");
            g.Note.Length = 1;
            g.Note.Word = "(";
            g.Note.Status = WordStatus.Correct;
            g.Note.Message = null;
            var shifted = new List<WordNote>();
            foreach (var wn in arms.Words)
            {
                wn.Start += g.InnerStart;
                shifted.Add(wn);
            }
            if (closed) shifted.Add(close);
            result.Words.InsertRange(at + 1, shifted);
            foreach (var m in arms.Messages) result.Messages.Add("Inescutcheon: " + m);
            if (arms.Field == null || arms.Field.Tinctures.Count == 0)
            {
                Mark(g, WordStatus.Wrong, "the inescutcheon's arms need a field, e.g. (Azure, a mullet or)");
                return false;
            }
            arms.Tattered = 0;
            o.Arms = arms;
            o.Tincture = arms.Field.Tinctures[0]; // stands for the whole arms where one colour is needed (previews)
            mentioned.AddRange(inner.mentioned);
            return true;
        }

        // ------------------------------------------------------------------ semé

        /// <summary>"semé of …", or a named semé ("billetty", "bezanty").</summary>
        private bool IsSemeStart() =>
            Cur != null && (Lexicon.IsSemeWord(Cur) || Lexicon.SemeForms.ContainsKey(Cur) || Lexicon.SemeNeedsArt.ContainsKey(Cur));

        /// <summary>
        ///     Reads a semé starting at its word and returns <paramref name="baseT"/> strewn with the charge
        ///     (2026-12-14), or <paramref name="baseT"/> unchanged when it can't be drawn (marked).
        ///     <paramref name="fine"/>: on an ordinary or charge, a smaller pattern than on the whole field.
        /// </summary>
        private Tincture ParseSeme(Tincture baseT, bool fine)
        {
            var c = ParseSemeCharge(out var word);
            if (c == null) return baseT;
            if (c.Tincture != null && c.Tincture.Kind == TinctureKind.Counterchanged)
            {
                Mark(word, WordStatus.Wrong, "a counterchanged semé needs a divided field: 'Per pale or and azure, semé of mullets counterchanged'");
                return baseT;
            }
            return MakeSeme(baseT, c, fine);
        }

        /// <summary>The whole field strewn ("Azure, semé of mullets or"); counterchanged on a divided field swaps per side.</summary>
        private void SemeField()
        {
            var c = ParseSemeCharge(out var word);
            if (c == null) return;
            var tinctures = result.Field.Tinctures;
            bool counter = c.Tincture != null && c.Tincture.Kind == TinctureKind.Counterchanged;
            if (counter && tinctures.Count != 2)
            {
                Mark(word, WordStatus.Wrong, "a counterchanged semé needs a field of two tinctures");
                return;
            }
            var plain = new List<Tincture>(tinctures); // each side takes the other side's own colour, not its semé
            for (int i = 0; i < tinctures.Count; i++)
            {
                var each = counter ? WithTincture(c, plain[1 - i]) : c;
                tinctures[i] = MakeSeme(plain[i], each, false);
            }
        }

        /// <summary>The charge a semé strews, its tincture included; null if it can't be drawn (marked).</summary>
        private Charge ParseSemeCharge(out Tok word)
        {
            word = Take();
            string w = word.Text;
            if (Lexicon.SemeNeedsArt.TryGetValue(w, out var what))
            {
                Mark(word, WordStatus.NotDrawnYet, $"{what} need art; drawn as the plain tincture for now");
                SkipSemeRest();
                return null;
            }
            if (Lexicon.SemeForms.TryGetValue(w, out var form))
            {
                var named = new Charge { Count = 1, Noun = form.Noun, Drawable = true };
                if (form.Implied != null)
                {
                    named.Tincture = new Tincture { Kind = Lexicon.Tinctures[form.Implied].Kind, Name = form.Implied };
                    Mark(word, WordStatus.Correct, $"semé of {Lexicon.PluralOf(form.Noun)} ({form.Implied})");
                }
                else if (TryTincture(out var nt, false, true)) named.Tincture = nt;
                else
                {
                    Mark(word, WordStatus.Wrong, $"{w} in what? e.g. '{w} or'");
                    return null;
                }
                if (named.Tincture.Kind == TinctureKind.Seme) { Mark(word, WordStatus.Wrong, "a semé of a semé"); return null; }
                return named;
            }
            // semé of <charge> <tincture>
            if (Cur != "of")
            {
                Mark(word, WordStatus.Wrong, "semé of what? e.g. 'semé of mullets or'");
                return null;
            }
            Take();
            if (AtEnd) { Mark(word, WordStatus.Wrong, "semé of what? e.g. 'semé of mullets or'"); return null; }
            if (Cur != null && (Lexicon.Numbers.ContainsKey(Cur) || IsDigits(Cur)) && Cur != "a")
                Take(WordStatus.Wrong, "a semé is strewn all over; it has no count");

            // The charge is read like any other, then taken back out of the arms: it lives in the tincture.
            // Everything a charge parse may touch is put back afterwards.
            var keepLastCharge = lastCharge;
            var keepLastObject = lastObject;
            var keepPlacement = pendingPlacement;
            var keepQuarters = pendingQuarters;
            bool keepOverAll = pendingOverAll;
            var keepEarly = earlyTincture;
            var keepAttitudes = new List<Tok>(attitudeToks);
            var keepAwaiting = new List<Ordinary>(awaitingTincture);
            pendingPlacement = Placement.None;
            pendingOverAll = false;
            awaitingTincture.Clear();
            var thing = ParseOrdinaryOrCharge();
            lastCharge = keepLastCharge;
            lastObject = keepLastObject;
            pendingPlacement = keepPlacement;
            pendingQuarters = keepQuarters;
            pendingOverAll = keepOverAll;
            earlyTincture = keepEarly;
            attitudeToks.Clear();
            attitudeToks.AddRange(keepAttitudes);
            awaitingTincture.Clear();
            awaitingTincture.AddRange(keepAwaiting);

            if (thing is Ordinary od)
            {
                result.Ordinaries.Remove(od);
                Mark(word, WordStatus.Wrong, "a semé is of small charges (mullets, billets…), not ordinaries");
                return null;
            }
            if (!(thing is Charge sc)) return null;
            result.Charges.Remove(sc);
            sc.Count = 1;
            sc.Placement = Placement.None;
            sc.Rows = null;
            if (sc.Tincture == null && sc.ArtKey == null && sc.PackName == null && sc.Drawable)
                return null; // "'mullet' needs a tincture" is already in the messages
            if (sc.Tincture != null && sc.Tincture.Kind == TinctureKind.Seme)
            {
                Mark(word, WordStatus.Wrong, "a semé of a semé");
                return null;
            }
            if (sc.Noun == "scroll")
            {
                Mark(word, WordStatus.Wrong, "a scroll or a wide picture can't be strewn as a semé");
                return null;
            }
            return sc;
        }

        /// <summary>After a semé that can't be drawn: its tincture, so it isn't reported as a second mistake.</summary>
        private void SkipSemeRest()
        {
            if (Cur == "of")
            {
                Take();
                while (!AtEnd && !CurTok.AfterComma && Cur != "and" && Cur != "on" && Cur != "between")
                {
                    bool tincture = Lexicon.Tinctures.ContainsKey(Cur);
                    Take(WordStatus.Correct);
                    if (tincture) break;
                }
                return;
            }
            if (Cur != null && Lexicon.Tinctures.ContainsKey(Cur)) Take();
        }

        private static Tincture MakeSeme(Tincture b, Charge c, bool fine) => new Tincture
        {
            Kind = TinctureKind.Seme,
            Name = b.Name + " semé of " + Lexicon.PluralOf(c.Noun) + (c.Tincture != null ? " " + c.Tincture.Name : ""),
            Base = b, SemeOf = c, Fine = fine,
            Hex = b.Kind == TinctureKind.Hex || b.Kind == TinctureKind.Tartan || b.Kind == TinctureKind.Fretty ? b.Hex
                : Lexicon.Palette.TryGetValue(b.Name, out var col) ? col : b.Hex,
        };

        /// <summary>A copy of a charge in another tincture (a counterchanged semé: one per side of the field).</summary>
        private static Charge WithTincture(Charge c, Tincture t) => new Charge
        {
            Count = 1, Noun = c.Noun, Attitudes = c.Attitudes, Tincture = t, Style = c.Style, Points = c.Points,
            Pierced = c.Pierced, Drawable = c.Drawable, ArtKey = c.ArtKey, PackName = c.PackName, Hash = c.Hash,
            PackIndex = c.PackIndex, Armed = c.Armed, Langued = c.Langued, Mask = c.Mask,
        };

        /// <summary>Words along an ordinary: a fess, chief, cross, pale or bend (one of them, not bars or pallets).</summary>
        private void OrdinaryInscription(Ordinary o)
        {
            if (Cur != "inscribed") return;
            var it = CurTok;
            var ins = ParseInscription();
            if (ins == null) return;
            bool ok = o.Count == 1 && (o.Kind == OrdinaryKind.Fess || o.Kind == OrdinaryKind.Chief || o.Kind == OrdinaryKind.Cross ||
                                       o.Kind == OrdinaryKind.Pale || o.Kind == OrdinaryKind.Bend || o.Kind == OrdinaryKind.BendSinister);
            if (ok) o.Inscription = ins;
            else Mark(it, WordStatus.Unsupported, "words go on a scroll, or along a fess, chief, cross, pale or bend");
        }

        /// <summary>inscribed "FOR ODIN" [in runes] [tincture]. Null if something's missing (marked).</summary>
        private Inscription ParseInscription()
        {
            var it = Take();
            if (AtEnd || !IsQuoted(Cur))
            {
                Mark(it, WordStatus.Wrong, "inscribed with what? Put the words in quotes: inscribed \"FOR ODIN\"");
                return null;
            }
            var qt = Take();
            string raw = qt.Note.Word;
            string text = raw.Trim().Trim('"', '\u201C', '\u201D').Trim();
            if (text.Length == 0) { Mark(qt, WordStatus.Wrong, "no words between the quotes"); return null; }
            int max = Lexicon.MaxInscription();
            if (text.Length > max && !trusted)
            {
                Mark(qt, WordStatus.Wrong, $"at most {max} characters on this server ({text.Length} here)");
                text = text.Substring(0, max);
            }
            var ins = new Inscription { Text = text, FromCode = trusted };
            if (Cur == "in" && Peek(1) == "runes")
            {
                Take(); Take();
                ins.Runes = true;
            }
            if (TryTincture(out var t, allowProper: false, allowCounterchanged: false)) ins.Tincture = t;
            return ins;
        }

        /// <summary>
        ///     "voided", "voided azure", "fimbriated or". Before the main tincture ("a cross voided gules") the
        ///     next tincture is the object's own, so a bare "voided" shows what's beneath; after it ("a mullet or
        ///     voided azure") a tincture is the colour inside.
        /// </summary>
        private void ParseStyle(Style style, bool beforeTincture)
        {
            while (!AtEnd)
            {
                if (Cur == "voided")
                {
                    var vt = Take();
                    style.Voided = true;
                    if (!beforeTincture && Cur == "of" && Peek(1) == "the" && Peek(2) == "field")
                    {
                        Take(); Take(); Take(); // "voided of the field" = shows the field, the default
                    }
                    else if (!beforeTincture && TryTincture(out var inner, false, false))
                        style.VoidTincture = inner;
                    continue;
                }
                if (Cur == "fimbriated")
                {
                    var ft = Take();
                    if (TryTincture(out var edge, false, false)) style.Fimbriation = edge;
                    else Mark(ft, WordStatus.Wrong, "fimbriated in what? e.g. 'fimbriated argent'");
                    continue;
                }
                break;
            }
        }

        /// <summary>"two and one", "3 and 2 and 1": explicit rows. Returns false (consuming nothing) if it isn't one.</summary>
        private bool TryRows(Charge c)
        {
            int start = pos;
            var rows = new List<int>();
            var first = CurTok;
            while (!AtEnd && Cur != "a" && Cur != "an" && (Lexicon.Numbers.ContainsKey(Cur) || IsDigits(Cur)))
            {
                int n;
                if (!Lexicon.Numbers.TryGetValue(Cur, out n) && !int.TryParse(Cur, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) break;
                rows.Add(n);
                pos++;
                if (Cur == "and" && Peek(1) != null && Peek(1) != "a" && Peek(1) != "an" &&
                    (Lexicon.Numbers.ContainsKey(Peek(1)) || IsDigits(Peek(1))))
                    pos++;
                else break;
            }
            // A number followed by a noun ("and two roundels") starts the next object, not a row list
            bool nounNext = Cur != null && (Lexicon.Ordinaries.ContainsKey(Cur) || Lexicon.Charges.ContainsKey(Cur) || Cur == "cross" || Cur == "crosses");
            if (rows.Count < 2 || nounNext)
            {
                pos = start;
                return false;
            }
            for (int i = start; i < pos; i++) Mark(toks[i], WordStatus.Correct);
            int sum = 0;
            foreach (int r in rows) sum += r;
            bool sane = true;
            foreach (int r in rows) if (r < 1 || r > 6) sane = false;
            if (sum != c.Count || !sane)
            {
                Mark(first, WordStatus.Wrong, sum != c.Count
                    ? $"these rows add up to {sum}, but there are {c.Count}"
                    : "rows of one to six");
                return true;
            }
            c.Rows = rows.ToArray();
            return true;
        }

        private Charge FinishCharge(Charge c, string impliedTincture)
        {
            if (pendingPlacement != Placement.None)
            {
                c.Placement = pendingPlacement;
                if (pendingPlacement == Placement.Quarters) c.Quarters = pendingQuarters;
                pendingPlacement = Placement.None;
            }

            // Attitudes, directions, and mullet details
            while (!AtEnd)
            {
                if (Cur == "of" && Peek(2) == "points" && Peek(1) != null && (Lexicon.Numbers.ContainsKey(Peek(1)) || IsDigits(Peek(1))))
                {
                    Take();
                    var nt = CurTok;
                    int n = TakeNumber();
                    Take();
                    if (c.Noun != "mullet")
                        Mark(nt, WordStatus.Wrong, "only mullets have a number of points");
                    else if (n < 4 || n > 8)
                        Mark(nt, WordStatus.Wrong, "four to eight points");
                    else c.Points = n;
                    continue;
                }
                if (TryMaskWord(c)) continue;
                if (Cur == "pierced")
                {
                    var pt = Take();
                    if (c.Noun == "mullet") c.Pierced = true;
                    else Mark(pt, WordStatus.Unsupported, "only pierced mullets are drawn so far");
                    continue;
                }
                if (Cur == "voided" || Cur == "fimbriated")
                {
                    ParseStyle(c.Style, beforeTincture: true);
                    continue;
                }
                if (TryRows(c)) continue;
                if (Lexicon.Attitudes.Contains(Cur))
                {
                    attitudeToks.Add(CurTok);
                    string a = Cur;
                    // Flips work on any drawn charge; trophy heads already face the front (caboshed, affronté)
                    bool drawnHere = c.Drawable && (Lexicon.IsFlip(a) || (a == "couped" && c.ArtKey == null) ||
                                                    (c.ArtKey != null && (a == "caboshed" || a == "affronte")));
                    c.Attitudes.Add(Take(drawnHere ? WordStatus.Correct : WordStatus.NotDrawnYet,
                        drawnHere || !c.Drawable ? null : $"'{a}' isn't drawn for a {c.Noun}").Text);
                    continue;
                }
                // "three roundels in pale argent": the arrangement before the tincture (the usual order)
                if (Cur == "in" && !CurTok.AfterComma && c.Placement == Placement.None && Peek(1) != null &&
                    (IsPlacementWord(Peek(1)) || IsPointStart(Peek(1), Peek(2))))
                {
                    Take();
                    if (Cur == "the") Take();
                    var placeTok = Take();
                    var place = PointFor(placeTok) ?? PlacementFor(placeTok.Text);
                    if (place == Placement.Bend && Cur == "sinister")
                    {
                        Take();
                        place = Placement.BendSinister;
                    }
                    if (place == Placement.None)
                        Mark(placeTok, WordStatus.Unsupported, $"'in {placeTok.Text}' isn't drawn yet; the charges keep their usual arrangement");
                    c.Placement = place;
                    continue;
                }
                if (Cur == "facing" && (Peek(1) == "left" || Peek(1) == "sinister"))
                {
                    Take(WordStatus.Passable, "the heraldic term is 'contourné'");
                    Take(WordStatus.Passable);
                    c.Attitudes.Add("contourne");
                    continue;
                }
                break;
            }

            if (earlyTincture != null)
            {
                c.Tincture = earlyTincture;
            }
            else if (impliedTincture != null)
            {
                c.Tincture = new Tincture { Kind = TinctureKind.Metal, Name = impliedTincture };
            }
            else
            {
                SkipFillers();
                var tincTok = CurTok;
                if (!TryTincture(out var t, allowProper: true, allowCounterchanged: true))
                {
                    if (c.ArtKey != null && pos > 0 && toks[pos - 1].Note.Status == WordStatus.Correct)
                        Mark(toks[pos - 1], WordStatus.Passable, "no tincture given: drawn in its own colours (blazon this as 'proper')");
                    else if (c.ArtKey == null)
                        result.Messages.Add($"'{c.Noun}' needs a tincture.");
                }
                else if (t.Kind == TinctureKind.Proper && Lexicon.IsGeometric(c.Noun))
                    Mark(tincTok, WordStatus.Wrong, $"a {c.Noun} has no natural colour; give it a tincture");
                else c.Tincture = t;
            }
            ParseStyle(c.Style, beforeTincture: false);
            while (TryMaskWord(c)) { }
            TryRows(c);
            if (c.Rows != null && c.Placement != Placement.None && c.Placement != Placement.Between && c.Placement != Placement.On)
                c.Rows = null; // "in pale" wins over a row list
            if (c.Tincture != null && c.Tincture.Kind != TinctureKind.Proper)
            {
                foreach (var o in awaitingTincture) o.Tincture = c.Tincture;
                awaitingTincture.Clear();
            }

            // "armed and langued gules", "armed or langued gules": the details named so far share the next tincture.
            // Picture charges draw armed/langued from their mask; other details are understood but not drawn.
            var pending = new List<Tok>();
            while (!AtEnd && Lexicon.ChargeDetails.Contains(Cur))
            {
                var dt = CurTok;
                bool drawn = c.ArtKey != null || c.PackName != null;
                bool layer = dt.Text == "langued" || Lexicon.IsArmedWord(dt.Text);
                Take(drawn && layer ? WordStatus.Correct : WordStatus.NotDrawnYet,
                    drawn && !layer ? $"'{dt.Text}' isn't drawn yet" : null);
                pending.Add(dt);
                if (Cur == "and" && Peek(1) != null && Lexicon.ChargeDetails.Contains(Peek(1))) { Take(); continue; }
                if (TryTincture(out var dtTinc, true, false))
                    foreach (var p in pending)
                    {
                        if (p.Text == "langued") c.Langued = dtTinc;
                        else if (Lexicon.IsArmedWord(p.Text)) c.Armed = dtTinc;
                    }
                else
                    Mark(dt, WordStatus.Wrong, $"{dt.Text} in what? e.g. '{dt.Text} gules'");
                pending.Clear();
            }

            if (Cur == "inscribed")
            {
                var it = CurTok;
                c.Inscription = ParseInscription();
                if (c.Inscription != null && c.Noun != "scroll")
                {
                    Mark(it, WordStatus.Unsupported, "only scrolls (and some ordinaries) carry words so far");
                    c.Inscription = null;
                }
            }
            if (Cur == "for" && Peek(1) == "difference")
            {
                // "a crescent argent for difference": a mark of cadency, small at the honour point over everything
                Take(WordStatus.Correct, "a mark of cadency: drawn small at the honour point, over everything");
                Take(WordStatus.Correct, "a mark of cadency: drawn small at the honour point, over everything");
                c.ForDifference = true;
                c.Placement = Placement.HonourPoint;
                c.Rows = null;
                if (c.Count > 1)
                {
                    Mark(toks[pos - 2], WordStatus.Wrong, "a mark of cadency is a single charge; drawn as one");
                    c.Count = 1;
                }
            }
            result.Charges.Add(c);
            lastCharge = c;
            lastObject = c;
            pendingOverAll = false; // a charge over all: laid over the ordinaries, as it is anyway
            return c;
        }

        // ------------------------------------------------------------------ tinctures, lines, numbers

        private bool IsReference() =>
            Cur == "of" && Peek(1) == "the" && Peek(2) != null && (Lexicon.Ordinals.ContainsKey(Peek(2)) || Peek(2) == "field");

        /// <summary>
        ///     Reads a tincture if the current word is one. Returns false without consuming anything if the word
        ///     clearly belongs elsewhere; consumes and marks a word that is a near-miss tincture.
        /// </summary>
        private bool TryTincture(out Tincture t, bool allowProper, bool allowCounterchanged)
        {
            if (!TryTinctureCore(out t, allowProper, allowCounterchanged)) return false;
            // "azure fretted or", "argent fretty gules": the tincture covered by an interlaced trellis
            // (after a comma it's about everything before: "Per pale or and vert, fretty gules" - see ParseObject)
            if ((Cur == "fretted" || Cur == "fretty") && !CurTok.AfterComma && t.Kind != TinctureKind.Proper && t.Kind != TinctureKind.Counterchanged)
            {
                var ft = Take();
                if (TryTinctureCore(out var fret, false, false)) t = MakeFretty(t, fret, fine: result.Field != null);
                else Mark(ft, WordStatus.Wrong, "fretted with what? e.g. 'fretted or'");
            }
            // "Azure semé of mullets or", "a fess gules billetty or": the tincture strewn with small charges
            if (IsSemeStart() && !CurTok.AfterComma && t.Kind != TinctureKind.Proper && t.Kind != TinctureKind.Counterchanged &&
                t.Kind != TinctureKind.Seme)
                t = ParseSeme(t, fine: result.Field != null);
            return true;
        }

        private static Tincture MakeFretty(Tincture b, Tincture fret, bool fine) => new Tincture
        {
            Kind = TinctureKind.Fretty, Name = b.Name + " fretty " + fret.Name, Base = b, Fret = fret, Fine = fine,
            Hex = b.Kind == TinctureKind.Hex || b.Kind == TinctureKind.Tartan ? b.Hex
                : Lexicon.Palette.TryGetValue(b.Name, out var c) ? c : b.Hex,
        };

        private bool TryTinctureCore(out Tincture t, bool allowProper, bool allowCounterchanged)
        {
            t = null;
            string w = Cur;
            if (w == null) return false;

            if (w == "tartan") return TryTartan(out t);

            if (Lexicon.Tinctures.TryGetValue(w, out var e))
            {
                var tt = Take(e.PassableNote == null ? WordStatus.Correct : WordStatus.Passable, e.PassableNote);
                t = new Tincture { Kind = e.Kind, Name = e.Canonical };
                tt.Note.Tincture = t;
                mentioned.Add(t);
                return true;
            }

            if (w.Length == 7 && w[0] == '#' && IsHex(w.Substring(1)))
            {
                var ht = Take();
                int rgb = int.Parse(w.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                t = new Tincture { Kind = TinctureKind.Hex, Name = w, Hex = new Rgba((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb) };
                ht.Note.Tincture = t;
                mentioned.Add(t);
                return true;
            }

            if (w == "proper")
            {
                if (!allowProper)
                {
                    Take(WordStatus.Wrong, "'proper' (natural colours) is only for charges");
                    return false;
                }
                Take();
                t = new Tincture { Kind = TinctureKind.Proper, Name = "proper" };
                return true;
            }

            if (w == "counterchanged")
            {
                if (!allowCounterchanged)
                {
                    Take(WordStatus.Wrong, "the field itself can't be counterchanged");
                    return false;
                }
                // Counterchanged takes the field's other tincture on each side of a division, so a field of one
                // tincture (a plain colour, a tartan, fretty) gives it nothing to swap (2026-10-26; drew magenta)
                if (result.Field != null && result.Field.Tinctures.Count < 2)
                    Take(WordStatus.Wrong, "counterchanged needs a divided field (per pale, quarterly…) to swap colours with; this field is one tincture");
                else
                    Take();
                t = new Tincture { Kind = TinctureKind.Counterchanged, Name = "counterchanged" };
                return true;
            }

            if (IsReference())
            {
                var ofTok = Take();
                Take();
                var which = Take();
                Tincture target = null;
                if (which.Text == "field")
                {
                    if (result.Field != null && result.Field.Tinctures.Count == 1)
                        target = result.Field.Tinctures[0];
                    else
                        Mark(which, WordStatus.Wrong, "'of the field' only works when the field is one tincture");
                }
                else
                {
                    int n = Lexicon.Ordinals[which.Text];
                    var distinct = DistinctMentioned();
                    if (n == -1 && distinct.Count > 0) target = distinct[distinct.Count - 1];
                    else if (n >= 1 && n <= distinct.Count) target = distinct[n - 1];
                    else Mark(which, WordStatus.Wrong, $"only {distinct.Count} tincture(s) named so far");
                }
                if (target == null) return false;
                t = target;
                which.Note.Tincture = target;
                return true;
            }

            // A misspelt tincture: consume it as Wrong with a suggestion, but only if it looks like one.
            if (!Lexicon.Ordinaries.ContainsKey(w) && !Lexicon.Charges.ContainsKey(w) && !Lexicon.Numbers.ContainsKey(w) &&
                w != "and" && w != "on" && w != "between" && w != "in" && !Lexicon.Fillers.Contains(w))
            {
                string s = Lexicon.Suggest(w);
                if (s != null && Lexicon.Tinctures.ContainsKey(s))
                {
                    Take(WordStatus.Wrong, $"did you mean '{s}'?");
                    return false;
                }
            }
            return false;
        }

        /// <summary>
        ///     tartan "B24 K4 B4 K4 B4 K20 G24 K6 G24 K20 B22 K4 B4": a tartan in place of a tincture (Hippo, 2026-10-15),
        ///     anywhere a tincture can go. Not blazon; this mod's own word, like "tattered". The quoted text is a
        ///     traditional threadcount (see <see cref="Tartan"/>); each stripe gets its own note and swatch.
        /// </summary>
        private bool TryTartan(out Tincture t)
        {
            t = null;
            var word = Take(WordStatus.Correct);
            if (AtEnd || !IsQuoted(Cur))
            {
                Mark(word, WordStatus.Wrong, "a tartan needs its threadcount in quotes, e.g. tartan \"K4 R24 K24 Y4\"");
                return false;
            }
            var q = Take(WordStatus.Correct);
            string raw = q.Note.Word;
            int open = 1;
            int close = raw.Length > 1 && IsQuote(raw[raw.Length - 1]) ? raw.Length - 1 : raw.Length;
            string inner = raw.Substring(open, Math.Max(0, close - open));
            var sett = Tartan.Parse(inner, q.Note.Start + open, result.Words, out string problem);
            if (sett == null)
            {
                Mark(q, WordStatus.Wrong, problem);
                return false;
            }
            if (problem != null) Mark(q, WordStatus.Passable, problem);
            t = new Tincture { Kind = TinctureKind.Tartan, Name = "tartan \"" + sett.Canonical + "\"", Hex = sett.Average, Sett = sett };
            int threads = sett.Threads.Length;
            Mark(word, WordStatus.Correct, "Heraldry Mod's own word, not blazon: a woven tartan, " +
                (sett.Repeating ? "a repeating sett" : "mirrored at its first and last stripes") +
                $", {threads} threads to the repeat");
            word.Note.Tincture = t;
            mentioned.Add(t);
            return true;
        }

        /// <summary>Distinct tinctures in order of first mention ("of the first" counts tinctures, not words).</summary>
        private List<Tincture> DistinctMentioned()
        {
            var list = new List<Tincture>();
            foreach (var t in mentioned)
            {
                bool seen = false;
                foreach (var x in list) if (x.Name == t.Name) { seen = true; break; }
                if (!seen) list.Add(t);
            }
            return list;
        }

        private LineKind TryLine()
        {
            if (Cur != null && Lexicon.Lines.TryGetValue(Cur, out var le))
            {
                Take(le.PassableNote == null ? WordStatus.Correct : WordStatus.Passable, le.PassableNote);
                return le.Kind;
            }
            if (Cur == "raguly" || Cur == "dovetailed" || Cur == "potenty" || Cur == "rayonny" || Cur == "urdy")
            {
                Take(WordStatus.Unsupported, $"'{Cur}' lines aren't supported yet; drawn straight");
            }
            return LineKind.Straight;
        }

        /// <summary>Reads a number word or digits. Range checks are the caller's job (limits differ).</summary>
        private int TakeNumber()
        {
            var t = Take();
            if (Lexicon.Numbers.TryGetValue(t.Text, out int n)) return n;
            if (!int.TryParse(t.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) || n < 1)
            {
                Mark(t, WordStatus.Wrong, "not a usable number");
                n = 1;
            }
            return n;
        }

        private void MarkUnknown(Tok t, bool asCharge = false)
        {
            if (t == null) return;
            string s = Lexicon.Suggest(t.Text);
            if (Lexicon.KnownWrong.TryGetValue(t.Text, out var why) && why != null)
                Mark(t, WordStatus.Wrong, why);
            else if (asCharge)
                Mark(t, WordStatus.Wrong, s != null
                    ? $"unknown charge '{t.Text}': did you mean '{s}'?"
                    : $"unknown charge '{t.Text}': misspelled, or not available on this server");
            else
                Mark(t, WordStatus.Wrong, s != null ? $"did you mean '{s}'?" : "not a heraldic term");
        }

        private static bool IsDigits(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (char c in s) if (c < '0' || c > '9') return false;
            return true;
        }

        private static bool IsHex(string s)
        {
            foreach (char c in s)
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            return true;
        }
    }
}
