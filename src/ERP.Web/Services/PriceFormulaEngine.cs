using System.Globalization;
using ERP.Web.Infrastructure;

namespace ERP.Web.Services;

/// <summary>Bộ tính công thức giá: biểu thức số học (+ − × ÷, ngoặc, số âm) với biến BASE, COST, QTY, DISC, MARKUP và hàm MIN, MAX, ROUND, ABS. Không thực thi mã tùy ý.</summary>
public static class PriceFormulaEngine
{
    public static readonly string[] Variables = { "BASE", "COST", "QTY", "DISC", "MARKUP" };

    public static decimal Evaluate(string expression, IDictionary<string, decimal> vars)
    {
        var p = new Parser(expression ?? "", new Dictionary<string, decimal>(vars, StringComparer.OrdinalIgnoreCase));
        var v = p.ParseAll();
        return v;
    }

    /// <summary>Kiểm tra cú pháp bằng cách tính thử với giá trị mẫu</summary>
    public static string? Validate(string expression)
    {
        try { Evaluate(expression, Variables.ToDictionary(x => x, _ => 1m)); return null; }
        catch (BusinessException ex) { return ex.Message; }
    }

    private sealed class Parser
    {
        private readonly string _s; private int _i; private readonly Dictionary<string, decimal> _vars;
        public Parser(string s, Dictionary<string, decimal> vars) { _s = s; _vars = vars; }

        public decimal ParseAll()
        {
            if (string.IsNullOrWhiteSpace(_s)) throw new BusinessException("Biểu thức trống.");
            var v = Expr(); Skip();
            if (_i < _s.Length) throw new BusinessException($"Biểu thức sai tại vị trí {_i + 1}: “{_s[_i]}”.");
            return v;
        }

        private void Skip() { while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++; }
        private bool Eat(char c) { Skip(); if (_i < _s.Length && _s[_i] == c) { _i++; return true; } return false; }

        private decimal Expr()
        {
            var v = Term();
            while (true) { if (Eat('+')) v += Term(); else if (Eat('-')) v -= Term(); else return v; }
        }

        private decimal Term()
        {
            var v = Factor();
            while (true)
            {
                if (Eat('*')) v *= Factor();
                else if (Eat('/')) { var d = Factor(); if (d == 0) throw new BusinessException("Chia cho 0 trong công thức."); v /= d; }
                else return v;
            }
        }

        private decimal Factor()
        {
            if (Eat('-')) return -Factor();
            if (Eat('+')) return Factor();
            if (Eat('(')) { var v = Expr(); if (!Eat(')')) throw new BusinessException("Thiếu dấu đóng ngoặc “)”."); return v; }
            Skip();
            if (_i < _s.Length && (char.IsDigit(_s[_i]) || _s[_i] == '.'))
            {
                var start = _i; while (_i < _s.Length && (char.IsDigit(_s[_i]) || _s[_i] == '.')) _i++;
                if (!decimal.TryParse(_s[start.._i], NumberStyles.Number, CultureInfo.InvariantCulture, out var n)) throw new BusinessException($"Số không hợp lệ: {_s[start.._i]}.");
                return n;
            }
            if (_i < _s.Length && (char.IsLetter(_s[_i]) || _s[_i] == '_'))
            {
                var start = _i; while (_i < _s.Length && (char.IsLetterOrDigit(_s[_i]) || _s[_i] == '_')) _i++;
                var name = _s[start.._i].ToUpperInvariant();
                if (Eat('(')) return Call(name);
                if (_vars.TryGetValue(name, out var val)) return val;
                throw new BusinessException($"Biến không hợp lệ: {name}. Dùng {string.Join(", ", Variables)}.");
            }
            throw new BusinessException(_i >= _s.Length ? "Biểu thức chưa hoàn chỉnh." : $"Ký tự không hợp lệ: “{_s[_i]}”.");
        }

        private decimal Call(string fn)
        {
            var args = new List<decimal>();
            if (!Eat(')'))
            {
                do { args.Add(Expr()); } while (Eat(','));
                if (!Eat(')')) throw new BusinessException("Thiếu dấu đóng ngoặc “)” của hàm " + fn + ".");
            }
            switch (fn)
            {
                case "MIN" when args.Count >= 2: return args.Min();
                case "MAX" when args.Count >= 2: return args.Max();
                case "ABS" when args.Count == 1: return Math.Abs(args[0]);
                case "ROUND" when args.Count is 1 or 2:
                    var digits = args.Count == 2 ? (int)args[1] : 0;
                    return digits >= 0 ? Math.Round(args[0], Math.Min(digits, 6), MidpointRounding.AwayFromZero) : RoundNeg(args[0], Math.Min(-digits, 9));
                default: throw new BusinessException($"Hàm không hợp lệ hoặc sai số tham số: {fn}. Dùng MIN, MAX, ROUND, ABS.");
            }
        }

        private static decimal RoundNeg(decimal v, int digits) { var f = (decimal)Math.Pow(10, digits); return Math.Round(v / f, 0, MidpointRounding.AwayFromZero) * f; }
    }
}
