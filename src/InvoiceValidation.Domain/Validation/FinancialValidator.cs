using InvoiceValidation.Domain.Entities;
using InvoiceValidation.Domain.Enums;
using static InvoiceValidation.Domain.Enums.RuleOutcome;

namespace InvoiceValidation.Domain.Validation;

public static class FinancialValidator
{
    public static string GroupPath(TaxGroup group) =>
        FormattableString.Invariant($"TaxGroups[{group.Category},{group.Rate?.Fraction:G29}]");

    public static IReadOnlyList<RuleCheck> Validate(InvoiceVersion version, RuleProfile profile)
    {
        if (version.Document.ScopeId != profile.ScopeId)
            throw new ArgumentException("The profile belongs to another scope.", nameof(profile));
        return new Evaluation(version.Data, profile.Config).Evaluate();
    }

    private sealed class Evaluation(InvoiceData data, RuleConfiguration config)
    {
        private readonly List<RuleCheck> _checks = [];
        private readonly Dictionary<string, FieldState> _states = data.Fields
            .GroupBy(f => f.FieldPath).ToDictionary(g => g.Key,
                g => g.Count() == 1 ? g.First().State : FieldState.Unrecognized);

        private FieldState? State(string path) => _states.TryGetValue(path, out var state) ? state : null;
        private bool Usable(string path) => State(path) is null or FieldState.Available or FieldState.Confirmed;
        private decimal? Amount(string path, decimal? value) => Usable(path) ? value : null;
        private decimal? Adjustment(string path, decimal? value) =>
            value is null && State(path) == FieldState.ConfirmedAbsent ? 0m : Amount(path, value);

        private decimal? Round(decimal? amount) => amount is decimal value
            ? Math.Round(value, config.DecimalPlaces, config.RoundingMode) : null;

        private RulePolicy Policy(string code) => config.Rules.GetValueOrDefault(code) ?? new RulePolicy();

        private void Add(string code, string path, RuleOutcome outcome, string message,
            decimal? actual = null, decimal? expected = null, decimal? tolerance = null)
        {
            var policy = Policy(code);
            if (!policy.Applicable)
            {
                outcome = NotApplicable;
                message = "Правило не застосовується за профілем.";
                actual = expected = tolerance = null;
            }
            _checks.Add(new RuleCheck(code, path, outcome, policy.Severity, message, policy.Required)
                { Actual = actual, Expected = expected, Tolerance = tolerance });
        }

        private void Compare(string code, string path, decimal? actual, decimal? expected)
        {
            var tolerance = Policy(code).Tolerance ?? config.AbsoluteTolerance;
            var outcome = actual is null || expected is null ? Unknown :
                Math.Abs(actual.Value - expected.Value) <= tolerance ? Pass : Fail;
            Add(code, path, outcome, outcome switch
            {
                Pass => "Відхилення в межах допуску.",
                Fail => "Відхилення перевищує допуск.",
                _ => "Недостатньо даних для порівняння сум."
            }, actual, expected, tolerance);
        }

        public IReadOnlyList<RuleCheck> Evaluate()
        {
            CheckFields();
            CheckLinesAndGroups();
            var gross = Amount("Gross", data.Gross);
            Compare("MR-08", "Gross", gross, Amount("Net", data.Net) + Amount("Tax", data.Tax));
            Compare("MR-09", "Payable", Amount("Payable", data.Payable),
                gross - Adjustment("Prepaid", data.Prepaid) + Adjustment("Rounding", data.Rounding));
            CheckPeriod();
            return _checks.AsReadOnly();
        }

        private void CheckFields()
        {
            var required = config.RequiredFields.ToHashSet(StringComparer.Ordinal);
            if (data.DocumentType is { } type && Usable("DocumentType") && Enum.IsDefined(type))
            {
                if (config.AdditionalRequiredFields.TryGetValue(type, out var extra))
                    required.UnionWith(extra);
            }
            else if (config.AdditionalRequiredFields.Count > 0)
                Add("MR-01", "RequiredFieldsByType", Unknown, "Невідомий тип документа.");

            if (required.Count == 0)
                Add("MR-01", "RequiredFields", NotApplicable, "Профіль не вимагає окремих реквізитів.");

            var formats = new Dictionary<string, RuleOutcome>();
            foreach (var (path, state) in _states)
            {
                if (state == FieldState.InvalidFormat) formats[path] = Fail;
                if (state == FieldState.Unrecognized) formats[path] = Unknown;
            }

            foreach (var path in required.Order(StringComparer.Ordinal))
            {
                var value = InvoiceData.ScalarFields[path].GetValue(data);
                var present = Usable(path) && value != null && (value is not string text || !string.IsNullOrWhiteSpace(text));
                Add("MR-01", path, present ? Pass : Fail,
                    present ? "Обов’язковий реквізит наявний." : "Немає придатного обов’язкового реквізиту.");
                formats.TryAdd(path, present ? Pass : Unknown);
            }

            if (data.Currency is { } currency && Usable("Currency"))
                formats["Currency"] = currency.Length == 3 && currency.All(char.IsAsciiLetterUpper) ? Pass : Fail;
            if (data.DocumentType is { } documentType && Usable("DocumentType"))
                formats["DocumentType"] = Enum.IsDefined(documentType) ? Pass : Fail;
            if (data.InvoiceDate.HasValue && Usable("InvoiceDate")) formats["InvoiceDate"] = Pass;
            if (data.ServiceFrom.HasValue && Usable("ServiceFrom")) formats["ServiceFrom"] = Pass;
            if (data.ServiceTo.HasValue && Usable("ServiceTo")) formats["ServiceTo"] = Pass;
            if (formats.Count == 0)
                Add("MR-02", "Format", NotApplicable, "Немає реквізитів для перевірки формату.");
            foreach (var (path, outcome) in formats.OrderBy(p => p.Key, StringComparer.Ordinal))
                Add("MR-02", path, outcome, outcome switch
                {
                    Pass => "Формат коректний.",
                    Fail => "Некоректний формат реквізиту.",
                    _ => "Формат неможливо перевірити."
                });
        }

        private void CheckPeriod()
        {
            if (data.ServiceFrom is null && data.ServiceTo is null &&
                State("ServiceFrom") == FieldState.ConfirmedAbsent && State("ServiceTo") == FieldState.ConfirmedAbsent)
                Add("MR-10", "ServicePeriod", NotApplicable, "Період не передбачено.");
            else if (!Usable("ServiceFrom") || !Usable("ServiceTo") || data.ServiceFrom is null || data.ServiceTo is null)
                Add("MR-10", "ServicePeriod", Unknown, "Потрібні обидві дати періоду.");
            else if (data.ServiceFrom > data.ServiceTo)
                Add("MR-10", "ServicePeriod", Fail, "Початок періоду пізніший за кінець.");
            else
                Add("MR-10", "ServicePeriod", Pass, "Порядок дат коректний.");
        }

        private void CheckLine(InvoiceLine line, string path, decimal? net)
        {
            var basis = Amount(path + ".PriceBaseQty", line.PriceBaseQty);
            if (!Policy("MR-03").Applicable || config.NetPriceBeforeAdjustments == false)
                Add("MR-03", path + ".Net", NotApplicable, "Формула ціни нетто не застосовується.");
            else if (config.NetPriceBeforeAdjustments is null)
                Add("MR-03", path + ".Net", Unknown, "Не встановлено спосіб визначення ціни.");
            else if (basis is <= 0)
                Add("MR-03", path + ".PriceBaseQty", Fail, "Базова кількість має бути додатною.");
            else
            {
                var expected = Amount(path + ".Quantity", line.Quantity) * Amount(path + ".Price", line.Price)
                    / basis - Adjustment(path + ".Allowance", line.Allowance) + Adjustment(path + ".Charge", line.Charge);
                Compare("MR-03", path + ".Net", net, Round(expected));
            }
        }

        private void CheckLinesAndGroups()
        {
            var totals = new Dictionary<(string Category, TaxRate Rate), decimal?>();
            var fullLines = data.LinesComplete && data.Lines.Count > 0;
            var fullGroups = data.TaxGroupsComplete && data.TaxGroups.Count > 0;
            var allocated = fullLines && fullGroups && data.AllocationComplete && data.AdjustmentsComplete;
            decimal? lineSum = fullLines ? 0m : null;
            if (data.Lines.Count == 0)
                Add("MR-03", "Lines", data.LinesComplete ? NotApplicable : Unknown, "Позиції відсутні.");

            foreach (var line in data.Lines)
            {
                var path = $"Lines[{line.LineNo}]";
                var net = Amount(path + ".Net", line.Net);
                CheckLine(line, path, net);
                lineSum += net;
                if (string.IsNullOrWhiteSpace(line.TaxCategory) || line.TaxRate is null ||
                    !Usable(path + ".TaxCategory") || !Usable(path + ".TaxRate"))
                {
                    allocated = false;
                    continue;
                }
                var key = (line.TaxCategory, line.TaxRate.Value);
                totals[key] = totals.GetValueOrDefault(key, 0m) + net;
            }

            var netTotal = Amount("Net", data.Net);
            Compare("MR-04", "Net", netTotal, data.AdjustmentsComplete
                ? lineSum - Adjustment("Allowance", data.Allowance) + Adjustment("Charge", data.Charge) : null);

            var keys = new HashSet<(string, TaxRate)>();
            var groupPaths = data.TaxGroups.GroupBy(GroupPath)
                .SelectMany(g => g.Select(item => (Group: item, Path: g.Count() == 1 ? g.Key : $"{g.Key}[{item.Id}]")))
                .ToArray();
            foreach (var (group, path) in groupPaths)
            {
                if (string.IsNullOrWhiteSpace(group.Category) || group.Rate is null ||
                    !Usable(path + ".Category") || !Usable(path + ".Rate") ||
                    !keys.Add((group.Category, group.Rate.Value)))
                    allocated = false;
            }
            allocated &= totals.Keys.All(keys.Contains);
            decimal? taxSum = fullGroups ? 0m : null;
            decimal? baseSum = allocated ? 0m : null;
            if (data.TaxGroups.Count == 0)
            {
                var outcome = data.TaxGroupsComplete ? NotApplicable : Unknown;
                Add("MR-05", "TaxGroups", outcome, "Податкові групи відсутні.");
                Add("MR-06", "TaxGroups", outcome, "Податкові групи відсутні.");
            }

            foreach (var (group, path) in groupPaths)
            {
                var basis = Amount(path + ".TaxableBase", group.TaxableBase);
                var tax = Amount(path + ".Tax", group.Tax);
                baseSum += basis;
                taxSum += tax;
                decimal? expectedBase = null;
                if (allocated && group.Category != null && group.Rate is { } rate)
                    expectedBase = totals.GetValueOrDefault((group.Category, rate), 0m)
                        - Adjustment(path + ".AllocatedAllowance", group.AllocatedAllowance)
                        + Adjustment(path + ".AllocatedCharge", group.AllocatedCharge);
                Compare("MR-05", path + ".TaxableBase", basis, expectedBase);

                if (group.Category is null || !Usable(path + ".Category") ||
                    !config.TaxByRate.TryGetValue(group.Category, out var applies))
                    Add("MR-06", path + ".Tax", Unknown, "Невідомий спосіб нарахування податку.");
                else if (!applies)
                    Add("MR-06", path + ".Tax", NotApplicable, "Категорія не передбачає розрахунку за ставкою.");
                else
                    Compare("MR-06", path + ".Tax", tax,
                        Usable(path + ".Rate") ? Round(basis * group.Rate?.Fraction) : null);
            }
            Compare("MR-07", "Tax", Amount("Tax", data.Tax), taxSum);
            Compare("MR-11", "Net", netTotal, baseSum);
        }
    }
}
