using System;
using System.Collections.Generic;
using Examine.Lucene.Providers;
using Examine.Lucene.Search;
using Examine.Search;
using Lucene.Net.Documents;
using Lucene.Net.Facet;
using Lucene.Net.Facet.SortedSet;
using Lucene.Net.Search;
using Microsoft.Extensions.Logging;

namespace Examine.Lucene.Indexing
{
    /// <summary>
    /// Represents a DateTime <see cref="IndexFieldRangeValueType{T}"/>
    /// </summary>
    public class DateTimeType : IndexFieldRangeValueType<DateTime>, IIndexFacetValueType
    {
        /// <summary>
        /// Specifies date granularity
        /// </summary>
        public DateResolution Resolution { get; }

        private readonly bool _isFacetable;
#pragma warning disable IDE0032 // Use auto property
        private readonly bool _taxonomyIndex;
#pragma warning restore IDE0032 // Use auto property

        /// <summary>
        /// Can be sorted by the normal field name
        /// </summary>
        public override string SortableFieldName => FieldName;

        /// <inheritdoc/>
        public bool IsTaxonomyFaceted => _taxonomyIndex;

        /// <inheritdoc/>
        public DateTimeType(string fieldName, bool isFacetable, bool taxonomyIndex, ILoggerFactory logger, DateResolution resolution, bool store)
            : base(fieldName, logger, store)
        {
            Resolution = resolution;
            _isFacetable = isFacetable;
            _taxonomyIndex = taxonomyIndex;
        }

        /// <inheritdoc/>
        [Obsolete("Use ctor with all parameters instead.")]
        public DateTimeType(string fieldName, ILoggerFactory logger, DateResolution resolution, bool store = true)
            : this(fieldName, false, false, logger, resolution, store)
        {
        }

        /// <inheritdoc/>
        public override void AddValue(Document doc, object? value)
        {
            // Support setting taxonomy path
            if (_isFacetable && _taxonomyIndex && value is object[] objArr && objArr != null && objArr.Length == 2)
            {
                if (!TryConvertDate(objArr[0], out var parsedVal))
                {
                    return;
                }

                if (!TryConvert(objArr[1], out string[]? parsedPathVal))
                {
                    return;
                }

                var val = DateToLong(parsedVal);

                doc.Add(new Int64Field(FieldName, val, Store ? Field.Store.YES : Field.Store.NO));
                doc.Add(new FacetField(FieldName, parsedPathVal));
                doc.Add(new NumericDocValuesField(FieldName, val));

                return;
            }

            base.AddValue(doc, value);
        }

        /// <inheritdoc/>
        protected override void AddSingleValue(Document doc, object value)
        {
            if (!TryConvertDate(value, out var parsedVal))
            {
                return;
            }

            var val = DateToLong(parsedVal);

            doc.Add(new Int64Field(FieldName,val, Store ? Field.Store.YES : Field.Store.NO));

            if (_isFacetable && _taxonomyIndex)
            {
                doc.Add(new FacetField(FieldName, val.ToString()));
                doc.Add(new NumericDocValuesField(FieldName, val));
            }
            else if (_isFacetable && !_taxonomyIndex)
            {
                doc.Add(new SortedSetDocValuesFacetField(FieldName, val.ToString()));
                doc.Add(new NumericDocValuesField(FieldName, val));
            }
        }

        /// <summary>
        /// Returns the ticks to be indexed, then use NumericRangeQuery to query against it
        /// </summary>
        /// <param name="date"></param>
        /// <returns></returns>
        protected long DateToLong(DateTime date) => DateTools.Round(date, Resolution).Ticks;

        /// <summary>
        /// Returns the ticks that would be indexed for the UTC equivalent of <paramref name="date"/>.
        /// </summary>
        internal long ToIndexedTicks(DateTimeOffset date) => DateToLong(date.UtcDateTime);

        private bool TryConvertDate(object value, out DateTime parsedVal)
        {
            if (value is DateTimeOffset dateTimeOffset)
            {
                parsedVal = dateTimeOffset.UtcDateTime;
                return true;
            }

            return TryConvert(value, out parsedVal);
        }

        /// <inheritdoc/>
        public override Query? GetQuery(string query)
        {
            if (!TryConvert(query, out DateTime parsedVal))
            {
                return null;
            }

            return GetQuery(parsedVal, parsedVal);
        }

        /// <inheritdoc/>
        public override Query GetQuery(DateTime? lower, DateTime? upper, bool lowerInclusive = true, bool upperInclusive = true)
        {
            return NumericRangeQuery.NewInt64Range(FieldName,
                lower != null ? DateToLong(lower.Value) : (long?)null,
                upper != null ? DateToLong(upper.Value) : (long?)null, lowerInclusive, upperInclusive);
        }

        /// <inheritdoc/>
        public virtual IEnumerable<KeyValuePair<string, IFacetResult>> ExtractFacets(IFacetExtractionContext facetExtractionContext, IFacetField field)
            => field.ExtractFacets(facetExtractionContext);
    }
}
