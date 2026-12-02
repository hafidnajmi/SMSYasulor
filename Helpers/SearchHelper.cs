using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UPMS.Web.Models.Entities;

namespace UPMS.Web.Helpers
{
    /// <summary>
    /// Shared multi-term, all-column search helpers across SMS controllers and services.
    /// </summary>
    public static class SearchHelper
    {
        private static readonly char[] TermSeparators = { ' ', ',', '+', ';' };

        /// <summary>
        /// Splits a search query into distinct lowercase tokens.
        /// </summary>
        public static List<string> SplitTerms(string? search)
        {
            if (string.IsNullOrWhiteSpace(search))
            {
                return new List<string>();
            }

            return search.Trim()
                .Split(TermSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(t => t.ToLowerInvariant())
                .Distinct()
                .ToList();
        }

        /// <summary>
        /// Strips whitespace and common barcode delimiters (-, _, /, .) for separator-tolerant matching.
        /// </summary>
        public static string CompactToken(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            return new string(raw.Where(c => !char.IsWhiteSpace(c) && c != '-' && c != '_' && c != '/' && c != '.').ToArray())
                .ToLowerInvariant();
        }

        /// <summary>
        /// Filters <see cref="MasterData"/> across all domain columns (tokenized AND across words).
        /// Optionally includes <paramref name="offersQuery"/> supplier names when searching Procurement catalog.
        /// </summary>
        public static IQueryable<MasterData> ApplyMasterDataSearch(
            IQueryable<MasterData> query,
            string? search,
            IQueryable<SupplierOffer>? offersQuery = null)
        {
            var terms = SplitTerms(search);
            foreach (var term in terms)
            {
                var t = term;
                var tc = CompactToken(term);
                var supplierMatchIds = offersQuery != null
                    ? offersQuery
                        .Where(o => o.SupplierName != null && o.SupplierName.ToLower().Contains(t) && o.MasterDataId != null)
                        .Select(o => o.MasterDataId!)
                        .Distinct()
                        .ToList()
                    : new List<string>();
                bool hasSupplierMatches = supplierMatchIds.Count > 0;

                query = query.Where(m =>
                    (m.Id != null && m.Id.ToLower().Contains(t)) ||
                    (m.Item != null && m.Item.ToLower().Contains(t)) ||
                    (m.Detail != null && m.Detail.ToLower().Contains(t)) ||
                    (m.Brand != null && m.Brand.ToLower().Contains(t)) ||
                    (m.Machine != null && m.Machine.ToLower().Contains(t)) ||
                    (m.UpArea != null && m.UpArea.ToLower().Contains(t)) ||
                    (m.Bin != null && m.Bin.ToLower().Contains(t)) ||
                    (m.Line != null && m.Line.ToLower().Contains(t)) ||
                    (m.Category != null && m.Category.ToLower().Contains(t)) ||
                    (m.Frequency != null && m.Frequency.ToLower().Contains(t)) ||
                    (m.BudgetCode != null && m.BudgetCode.ToLower().Contains(t)) ||
                    (m.Currency != null && m.Currency.ToLower().Contains(t)) ||
                    (m.LastUpdatedBy != null && m.LastUpdatedBy.ToLower().Contains(t)) ||
                    (m.CurrentStock != null && m.CurrentStock.Value.ToString().Contains(t)) ||
                    (m.SafetyStock != null && m.SafetyStock.Value.ToString().Contains(t)) ||
                    (m.CurrentUnitPrice != null && m.CurrentUnitPrice.Value.ToString().Contains(t)) ||
                    (tc.Length >= 2 && (
                        (m.Id != null && m.Id.Replace("-", "").Replace(" ", "").Replace("_", "").Replace("/", "").Replace(".", "").ToLower().Contains(tc)) ||
                        (m.Bin != null && m.Bin.Replace("-", "").Replace(" ", "").Replace("_", "").Replace("/", "").Replace(".", "").ToLower().Contains(tc))
                    )) ||
                    (hasSupplierMatches && m.Id != null && supplierMatchIds.Contains(m.Id))
                );
            }
            return query;
        }

        /// <summary>
        /// In-memory all-column tokenized match (case-insensitive &amp; separator-tolerant).
        /// Returns true when every search token matches at least one supplied field value.
        /// </summary>
        public static bool MatchesAllTerms(string? search, params object?[] values)
        {
            var terms = SplitTerms(search);
            if (terms.Count == 0) return true;

            var texts = new List<string>(values.Length);
            foreach (var v in values)
            {
                if (v is null) continue;
                if (v is DateTime dt)
                {
                    texts.Add(dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
                    texts.Add(dt.ToString("dd MMM yyyy", CultureInfo.InvariantCulture));
                }
                else
                {
                    var s = Convert.ToString(v, CultureInfo.InvariantCulture);
                    if (!string.IsNullOrWhiteSpace(s))
                    {
                        texts.Add(s);
                    }
                }
            }

            if (texts.Count == 0) return false;

            foreach (var term in terms)
            {
                var tc = CompactToken(term);
                bool matched = texts.Any(txt =>
                    txt.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    (tc.Length >= 2 && CompactToken(txt).Contains(tc, StringComparison.OrdinalIgnoreCase)));

                if (!matched) return false;
            }

            return true;
        }
    }
}
