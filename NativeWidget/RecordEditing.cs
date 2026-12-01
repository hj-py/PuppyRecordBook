using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

internal static class RecordEditing
{
    internal static decimal? Grams(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var match = Regex.Match(text.Trim(), @"^(\d+(?:[.,]\d+)?)\s*(?:g|grams?)?$", RegexOptions.IgnoreCase);
        if (!match.Success || !decimal.TryParse(match.Groups[1].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
            throw new ArgumentException("Enter a non-negative food amount in grams, such as 80 or 80.5g.");
        if (value > 1000000) throw new ArgumentException("Food amount is too large.");
        return value;
    }

    internal static string FormatGrams(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture) + "g";

    internal static void ApplyFoodAmount(PuppyRecord original, PuppyRecord replacement, string amount, IReadOnlyList<string> componentAmounts)
    {
        replacement.Amount = amount.Trim();
        if (original.Type != "food" || original.FoodKind == "snack" || !string.IsNullOrEmpty(original.SnackName)) return;
        replacement.FoodComponents = original.FoodComponents.Select(component => new FoodComponent { Name = component.Name, Amount = component.Amount }).ToList();
        if (replacement.FoodComponents.Count > 1)
        {
            if (componentAmounts.Count != replacement.FoodComponents.Count) throw new ArgumentException("Check both food amounts before saving.");
            decimal total = 0;
            var hasAmount = false;
            for (var index = 0; index < componentAmounts.Count; index++)
            {
                var grams = Grams(componentAmounts[index]);
                replacement.FoodComponents[index].Amount = grams.HasValue ? FormatGrams(grams.Value) : "";
                if (grams.HasValue) { total += grams.Value; hasAmount = true; }
            }
            replacement.Amount = hasAmount ? FormatGrams(total) : "";
        }
        else if (replacement.Amount != original.Amount)
        {
            var grams = Grams(replacement.Amount);
            replacement.Amount = grams.HasValue ? FormatGrams(grams.Value) : "";
            if (replacement.FoodComponents.Count == 1) replacement.FoodComponents[0].Amount = replacement.Amount;
        }
        string Mixture(IEnumerable<FoodComponent> components) => string.Join(" + ", components.Select(component => $"{component.Amount} {component.Name}".Trim()));
        var oldPrefix = Mixture(original.FoodComponents);
        if (oldPrefix.Length > 0 && (replacement.Note == oldPrefix || replacement.Note.StartsWith(oldPrefix + " - ", StringComparison.Ordinal)))
            replacement.Note = Mixture(replacement.FoodComponents) + replacement.Note.Substring(oldPrefix.Length);
    }

    internal static bool IsSaveKey(Keys keyData) => keyData == Keys.Enter;
}
