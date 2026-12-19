using System.Globalization;
using System.Runtime.InteropServices;

namespace GlassDock;

/// <summary>
/// The launcher's calculator: "12*8", "(4+6)/3", "2^10", "15% of 80", "3,5*2".
/// A small parser, no code evaluation, so anything else is simply not a sum.
/// </summary>
internal static class Calculator
{
    public static bool TryEvaluate(string text, out double value)
    {
        value = 0;
        string s = text.Trim();
        if (s.StartsWith('=')) s = s[1..];
        s = s.Replace(" ", "").Replace('×', '*').Replace('÷', '/').Replace('x', '*').Replace('X', '*');
        // "15%of80" → 15% * 80
        s = s.Replace("%of", "%*", StringComparison.OrdinalIgnoreCase).Replace("%von", "%*", StringComparison.OrdinalIgnoreCase)
             .Replace("%de", "%*", StringComparison.OrdinalIgnoreCase);
        if (s.Length == 0 || !s.Any(char.IsDigit)) return false;
        // Needs an operator (a bare number isn't a calculation), unless typed after "=".
        if (!text.TrimStart().StartsWith('=') && !s.Skip(1).Any(c => "+-*/^%".Contains(c))) return false;
        // A comma is the decimal mark in German, French, Spanish and Portuguese (2,5); in
        // English it groups thousands (1,000) unless it can't be read that way.
        if (L.Culture.NumberFormat.NumberDecimalSeparator == "," && !s.Contains('.')) s = s.Replace(',', '.');
        else
        {
            s = System.Text.RegularExpressions.Regex.Replace(s, @"(?<=\d),(?=\d{3}(\D|$))", "");
            s = s.Replace(',', '.');
        }
        var p = new Parser(s);
        try
        {
            double v = p.Expr();
            if (!p.Done || double.IsNaN(v) || double.IsInfinity(v)) return false;
            value = v;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string Format(double v)
    {
        if (Math.Abs(v) >= 1e15 || (Math.Abs(v) < 1e-6 && v != 0)) return v.ToString("G10", L.Culture);
        return Math.Round(v, 10).ToString("#,0.##########", L.Culture);
    }

    private sealed class Parser
    {
        private readonly string _s;
        private int _i;
        public Parser(string s) => _s = s;
        public bool Done => _i >= _s.Length;
        private char Peek => _i < _s.Length ? _s[_i] : '\0';

        public double Expr()
        {
            double v = Term();
            while (Peek is '+' or '-')
            {
                char op = _s[_i++];
                double r = Term();
                v = op == '+' ? v + r : v - r;
            }
            return v;
        }

        private double Term()
        {
            double v = Power();
            while (Peek is '*' or '/')
            {
                char op = _s[_i++];
                double r = Power();
                v = op == '*' ? v * r : v / r;
            }
            return v;
        }

        private double Power()
        {
            double v = Unary();
            if (Peek == '^')
            {
                _i++;
                v = Math.Pow(v, Power()); // right-associative
            }
            return v;
        }

        private double Unary()
        {
            if (Peek == '-') { _i++; return -Unary(); }
            if (Peek == '+') { _i++; return Unary(); }
            double v = Atom();
            while (Peek == '%') { _i++; v /= 100; }
            return v;
        }

        private double Atom()
        {
            if (Peek == '(')
            {
                _i++;
                double v = Expr();
                if (Peek != ')') throw new FormatException();
                _i++;
                return v;
            }
            int start = _i;
            while (char.IsDigit(Peek) || Peek == '.') _i++;
            if (start == _i) throw new FormatException();
            return double.Parse(_s.AsSpan(start, _i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Puts text on the clipboard.</summary>
    public static bool CopyText(string text)
    {
        if (!OpenClipboard(0)) return false;
        try
        {
            EmptyClipboard();
            int bytes = (text.Length + 1) * 2;
            nint h = GlobalAlloc(0x0002 /* GMEM_MOVEABLE */, (nuint)bytes);
            if (h == 0) return false;
            nint p = GlobalLock(h);
            Marshal.Copy(text.ToCharArray(), 0, p, text.Length);
            Marshal.WriteInt16(p, text.Length * 2, 0);
            GlobalUnlock(h);
            if (SetClipboardData(13 /* CF_UNICODETEXT */, h) == 0) { GlobalFree(h); return false; }
            return true;
        }
        finally
        {
            CloseClipboard();
        }
    }

    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint data);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint h);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint h);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint h);
}
