using System;
using System.Collections.Generic;
using System.Diagnostics;
using Examine.Lucene.Indexing;
using Examine.Search;
using Lucene.Net.Analysis;
using Lucene.Net.Documents;
using Lucene.Net.Facet;
using Lucene.Net.Search;

namespace Examine.Lucene.Search
{
    /// <summary>
    /// This class is used to query against Lucene.Net
    /// </summary>
    [DebuggerDisplay("Category: {Category}, LuceneQuery: {Query}")]
    public class LuceneSearchQuery : LuceneSearchQueryBase, IQueryExecutor
    {
        private readonly ISearchContext _searchContext;
        private readonly FacetsConfig? _facetsConfig;
        private ISet<string>? _fieldsToLoad = null;
        private readonly IList<IFacetField> _facetFields = new List<IFacetField>();

        // Cached on first Execute(); ExamineValue boxing + TermQuery alloc saved on each subsequent call.
        private Query? _categoryFilterQuery;

        /// <inheritdoc/>
        [Obsolete("To be removed in Examine V5")]
        public LuceneSearchQuery(
            ISearchContext searchContext,
            string category, Analyzer analyzer, LuceneSearchOptions searchOptions, BooleanOperation occurance)
            : base(CreateQueryParser(searchContext, analyzer, searchOptions), category, searchOptions, occurance)
        {
            _searchContext = searchContext;
        }

        /// <inheritdoc/>
        public LuceneSearchQuery(
            ISearchContext searchContext,
            string? category, Analyzer analyzer, LuceneSearchOptions searchOptions, BooleanOperation occurance, FacetsConfig facetsConfig)
            : base(CreateQueryParser(searchContext, analyzer, searchOptions), category, searchOptions, occurance)
        {   
            _searchContext = searchContext;
            _facetsConfig = facetsConfig;
        }

        private static ExamineMultiFieldQueryParser CreateQueryParser(ISearchContext searchContext, Analyzer analyzer, LuceneSearchOptions searchOptions)
        {
            var parser = new ExamineMultiFieldQueryParser(searchContext, LuceneInfo.CurrentVersion, analyzer);

            if (searchOptions != null)
            {
                if (searchOptions.LowercaseExpandedTerms.HasValue)
                {
                    parser.LowercaseExpandedTerms = searchOptions.LowercaseExpandedTerms.Value;
                }
                if (searchOptions.AllowLeadingWildcard.HasValue)
                {
                    parser.AllowLeadingWildcard = searchOptions.AllowLeadingWildcard.Value;
                }
                if (searchOptions.EnablePositionIncrements.HasValue)
                {
                    parser.EnablePositionIncrements = searchOptions.EnablePositionIncrements.Value;
                }
                if (searchOptions.MultiTermRewriteMethod != null)
                {
                    parser.MultiTermRewriteMethod = searchOptions.MultiTermRewriteMethod;
                }
                if (searchOptions.FuzzyPrefixLength.HasValue)
                {
                    parser.FuzzyPrefixLength = searchOptions.FuzzyPrefixLength.Value;
                }
                if (searchOptions.Locale != null)
                {
                    parser.Locale = searchOptions.Locale;
                }
                if (searchOptions.TimeZone != null)
                {
                    parser.TimeZone = searchOptions.TimeZone;
                }
                if (searchOptions.PhraseSlop.HasValue)
                {
                    parser.PhraseSlop = searchOptions.PhraseSlop.Value;
                }
                if (searchOptions.FuzzyMinSim.HasValue)
                {
                    parser.FuzzyMinSim = searchOptions.FuzzyMinSim.Value;
                }
                if (searchOptions.DateResolution.HasValue)
                {
                    parser.SetDateResolution(searchOptions.DateResolution.Value);
                }
            }

            return parser;
        }

        /// <summary>
        /// Sets the order by of the query
        /// </summary>
        /// <param name="fields"></param>
        /// <returns></returns>
        public virtual IBooleanOperation OrderBy(params SortableField[] fields) => OrderByInternal(false, fields);

        /// <summary>
        /// Sets the order by of the query in a descending manner
        /// </summary>
        /// <param name="fields"></param>
        /// <returns></returns>
        public virtual IBooleanOperation OrderByDescending(params SortableField[] fields) => OrderByInternal(true, fields);

        /// <inheritdoc/>
        public override IBooleanOperation Field<T>(string fieldName, T fieldValue)
            => RangeQueryInternal<T>(fieldName, fieldValue, fieldValue, true, true, Occurrence);

        /// <inheritdoc/>
        public override IBooleanOperation ManagedQuery(string query, string[]? fields = null)
            => ManagedQueryInternal(query, fields, Occurrence);

        /// <inheritdoc/>
        public override IBooleanOperation RangeQuery<T>(string[] fields, T? min, T? max, bool minInclusive = true, bool maxInclusive = true)
            => RangeQueryInternal(fields, min, max, minInclusive, maxInclusive, Occurrence);

        /// <inheritdoc/>
        protected override INestedBooleanOperation FieldNested<T>(string fieldName, T fieldValue)
            => RangeQueryInternal<T>(fieldName, fieldValue, fieldValue, true, true, Occurrence);

        /// <inheritdoc/>
        protected override INestedBooleanOperation ManagedQueryNested(string query, string[]? fields = null)
            => ManagedQueryInternal(query, fields, Occurrence);

        /// <inheritdoc/>
        protected override INestedBooleanOperation RangeQueryNested<T>(string[] fields, T? min, T? max, bool minInclusive = true, bool maxInclusive = true)
            => RangeQueryInternal(fields, min, max, minInclusive, maxInclusive, Occurrence);

        internal LuceneBooleanOperationBase ManagedQueryInternal(string query, string[]? fields, Occur occurance)
        {
            Query.Add(new LateBoundQuery(() =>
            {
                //if no fields are specified then use all fields
                fields ??= AllFields;

                // Inline loop replaces Select+OfType LINQ chain to eliminate two state-machine
                // allocations (SelectIterator + OfTypeIterator) per ManagedQuery call.
                //Strangely we need an inner and outer query. If we don't do this then the lucene syntax returned is incorrect 
                //since it doesn't wrap in parenthesis properly. I'm unsure if this is a lucene issue (assume so) since that is what
                //is producing the resulting lucene string syntax. It might not be needed internally within Lucene since it's an object
                //so it might be the ToString() that is the issue.
                var outer = new BooleanQuery();
                var inner = new BooleanQuery();

                foreach (var f in fields)
                {
                    var type = _searchContext.GetFieldValueType(f);
                    if (type == null)
                    {
                        continue;
                    }

                    var q = type.GetQuery(query);

                    if (q != null)
                    {
                        //CriteriaContext.ManagedQueries.Add(new KeyValuePair<IIndexFieldValueType, Query>(type, q));
                        inner.Add(q, Occur.SHOULD);
                    }
                }

                outer.Add(inner, Occur.SHOULD);

                return outer;
            }), occurance);

            return CreateOp();
        }

        internal LuceneBooleanOperationBase RangeQueryInternal<T>(string[] fields, T? min, T? max, bool minInclusive, bool maxInclusive, Occur occurance)
            where T : struct
        {
            Query.Add(new LateBoundQuery(() =>
            {
                //Strangely we need an inner and outer query. If we don't do this then the lucene syntax returned is incorrect 
                //since it doesn't wrap in parenthesis properly. I'm unsure if this is a lucene issue (assume so) since that is what
                //is producing the resulting lucene string syntax. It might not be needed internally within Lucene since it's an object
                //so it might be the ToString() that is the issue.
                var outer = new BooleanQuery();
                var inner = new BooleanQuery();

                foreach (var f in fields)
                {
                    var valueType = _searchContext.GetFieldValueType(f);

                    if (valueType is IIndexRangeValueType<T> type)
                    {
                        var q = type.GetQuery(min, max, minInclusive, maxInclusive);

                        if (q != null)
                        {
                            //CriteriaContext.FieldQueries.Add(new KeyValuePair<IIndexFieldValueType, Query>(type, q));
                            inner.Add(q, Occur.SHOULD);
                        }
                    }
                    else if(typeof(T) == typeof(DateOnly) && valueType is IIndexRangeValueType<DateTime> dateOnlyType)
                    {
                        var minValueTime = minInclusive ? TimeOnly.MinValue : TimeOnly.MaxValue;
                        var minValue = min.HasValue ? (min.Value as DateOnly?)?.ToDateTime(minValueTime) : null;

                        var maxValueTime = maxInclusive ? TimeOnly.MaxValue : TimeOnly.MinValue;
                        var maxValue = max.HasValue ? (max.Value as DateOnly?)?.ToDateTime(maxValueTime) : null;

                        var q = dateOnlyType.GetQuery(minValue, maxValue, minInclusive, maxInclusive);

                        if (q != null)
                        {
                            inner.Add(q, Occur.SHOULD);
                        }
                    }
                    else
                    {
                        throw new InvalidOperationException($"Could not perform a range query on the field {f}, it's value type is {valueType?.GetType()}");
                    }
                }

                outer.Add(inner, Occur.SHOULD);

                return outer;
            }), occurance);

            return CreateOp();
        }

        // Single-field overload — avoids the string[1] heap allocation of the array overload above.
        // Called by Field<T> and FieldNested<T> when only one field is involved.
        internal LuceneBooleanOperationBase RangeQueryInternal<T>(string field, T? min, T? max, bool minInclusive, bool maxInclusive, Occur occurance)
            where T : struct
        {
            Query.Add(new LateBoundQuery(() =>
            {
                var outer = new BooleanQuery();
                var inner = new BooleanQuery();

                var valueType = _searchContext.GetFieldValueType(field);

                if (valueType is IIndexRangeValueType<T> type)
                {
                    var q = type.GetQuery(min, max, minInclusive, maxInclusive);

                    if (q != null)
                    {
                        inner.Add(q, Occur.SHOULD);
                    }
                }
#if !NETSTANDARD2_0 && !NETSTANDARD2_1
                else if (typeof(T) == typeof(DateOnly) && valueType is IIndexRangeValueType<DateTime> dateOnlyType)
                {
                    TimeOnly minValueTime = minInclusive ? TimeOnly.MinValue : TimeOnly.MaxValue;
                    var minValue = min.HasValue ? (min.Value as DateOnly?)?.ToDateTime(minValueTime) : null;

                    TimeOnly maxValueTime = maxInclusive ? TimeOnly.MaxValue : TimeOnly.MinValue;
                    var maxValue = max.HasValue ? (max.Value as DateOnly?)?.ToDateTime(maxValueTime) : null;

                    var q = dateOnlyType.GetQuery(minValue, maxValue, minInclusive, maxInclusive);

                    if (q != null)
                    {
                        inner.Add(q, Occur.SHOULD);
                    }
                }
#endif
                else
                {
                    throw new InvalidOperationException($"Could not perform a range query on the field {field}, it's value type is {valueType?.GetType()}");
                }

                outer.Add(inner, Occur.SHOULD);

                return outer;
            }), occurance);

            return CreateOp();
        }

        /// <inheritdoc />
        public ISearchResults Execute(QueryOptions? options = null) => Search(options);

        /// <summary>
        /// Performs a search with a maximum number of results
        /// </summary>
        private ISearchResults Search(QueryOptions? options)
        {
            // capture local
            var query = Query;

            if (!string.IsNullOrEmpty(Category))
            {
                // rebuild the query
                var existingClauses = query.Clauses;

                if (existingClauses.Count == 0)
                {
                    // Nothing to search. This can occur in cases where an analyzer for a field doesn't return
                    // anything since it strips all values.
                    return EmptySearchResults.Instance;
                }

                // TODO: Use a Filter for category, not a query
                // https://cwiki.apache.org/confluence/display/lucene/ImproveSearchingSpeed
                // Cache on first use: Category is invariant per query instance; the resulting TermQuery
                // is immutable and safe to share across multiple Execute() calls.
                _categoryFilterQuery ??= GetFieldInternalQuery(ExamineFieldNames.CategoryFieldName, ExamineValue.Create(Examineness.Default, Category));

                query = new BooleanQuery
                {
                    // prefix the category field query as a must
                    { _categoryFilterQuery, Occur.MUST }
                };

                // add the ones that were already existing
                foreach (var c in existingClauses)
                {
                    query.Add(c);
                }
            }

            var executor = new LuceneSearchExecutor(options, query, SortFieldsIfSet ?? (IEnumerable<SortField>)Array.Empty<SortField>(), _searchContext, _fieldsToLoad, _facetFields, _facetsConfig);

            var pagesResults = executor.Execute();

            return pagesResults;
        }        

        /// <summary>
        /// Internal operation for adding the ordered results
        /// </summary>
        /// <param name="descending">if set to <c>true</c> [descending].</param>
        /// <param name="fields">The field names.</param>
        /// <returns>A new <see cref="IBooleanOperation"/> with the clause appended</returns>
        private LuceneBooleanOperationBase OrderByInternal(bool descending, params SortableField[] fields)
        {
            if (fields == null)
            {
                throw new ArgumentNullException(nameof(fields));
            }

            foreach (var f in fields)
            {
                var fieldName = f.FieldName;

                var defaultSort =  SortFieldType.STRING;

                switch (f.SortType)
                {
                    case SortType.Score:
                        defaultSort = SortFieldType.SCORE;
                        break;
                    case SortType.DocumentOrder:
                        defaultSort = SortFieldType.DOC;
                        break;
                    case SortType.String:
                        defaultSort = SortFieldType.STRING;
                        break;
                    case SortType.Int:
                        defaultSort = SortFieldType.INT32;
                        break;
                    case SortType.Float:
                        defaultSort = SortFieldType.SINGLE;
                        break;
                    case SortType.Long:
                        defaultSort = SortFieldType.INT64;
                        break;
                    case SortType.Double:
                        defaultSort = SortFieldType.DOUBLE;
                        break;                   
                    default:
                        throw new ArgumentOutOfRangeException();
                }

                //get the sortable field name if this field type has one
                var valType = _searchContext.GetFieldValueType(fieldName);

                if (valType?.SortableFieldName != null)
                {
                    fieldName = valType.SortableFieldName;
                }

                SortFields.Add(new SortField(fieldName, defaultSort, descending));
            }

            return CreateOp();
        }

        internal IBooleanOperation SelectFieldsInternal(ISet<string> loadedFieldNames)
        {
            _fieldsToLoad = loadedFieldNames;
            return CreateOp();
        }

        internal IBooleanOperation SelectFieldInternal(string fieldName)
        {
            _fieldsToLoad = new HashSet<string>(1) { fieldName };
            return CreateOp();
        }

        /// <summary>
        /// Selects all fields
        /// </summary>
        /// <returns></returns>
        public IBooleanOperation SelectAllFieldsInternal()
        {
            _fieldsToLoad = null;
            return CreateOp();
        }

        /// <summary>
        /// Creates a new <see cref="LuceneBooleanOperation"/>
        /// </summary>
        /// <returns></returns>
        protected override LuceneBooleanOperationBase CreateOp() => new LuceneBooleanOperation(this);

        internal IFacetOperations FacetInternal(string field, Action<IFacetQueryField>? facetConfiguration, params string[] values)
        {
            values ??= Array.Empty<string>();

            var valueType = _searchContext.GetFieldValueType(field) as IIndexFacetValueType;

            var facet = new FacetFullTextField(field, values, GetFacetField(field), isTaxonomyIndexed: valueType?.IsTaxonomyFaceted ?? false);

            facetConfiguration?.Invoke(new FacetQueryField(facet));

            _facetFields.Add(facet);

            return new LuceneFacetOperation(this);
        }

        internal IFacetOperations FacetInternal(string field, params DoubleRange[] doubleRanges)
        {
            doubleRanges ??= Array.Empty<DoubleRange>();

            var valueType = _searchContext.GetFieldValueType(field) as IIndexFacetValueType;
            var facet = new FacetDoubleField(field, doubleRanges, GetFacetField(field), isTaxonomyIndexed: valueType?.IsTaxonomyFaceted ?? false);

            _facetFields.Add(facet);

            return new LuceneFacetOperation(this);
        }

        internal IFacetOperations FacetInternal(string field, params FloatRange[] floatRanges)
        {
            floatRanges ??= Array.Empty<FloatRange>();

            var valueType = _searchContext.GetFieldValueType(field) as IIndexFacetValueType;
            var facet = new FacetFloatField(field, floatRanges, GetFacetField(field), isTaxonomyIndexed: valueType?.IsTaxonomyFaceted ?? false);

            _facetFields.Add(facet);

            return new LuceneFacetOperation(this);
        }

        internal IFacetOperations FacetInternal(string field, params Int64Range[] longRanges)
        {
            longRanges ??= Array.Empty<Int64Range>();

            var valueType = _searchContext.GetFieldValueType(field) as IIndexFacetValueType;
            var facet = new FacetLongField(field, longRanges, GetFacetField(field), isTaxonomyIndexed: valueType?.IsTaxonomyFaceted ?? false);

            _facetFields.Add(facet);

            return new LuceneFacetOperation(this);
        }

        internal IFacetOperations FacetInternal(string field, params DateTimeOffsetRange[] dateTimeRanges)
        {
            dateTimeRanges ??= Array.Empty<DateTimeOffsetRange>();

            var fieldValueType = _searchContext.GetFieldValueType(field);
            var dateTimeType = fieldValueType as DateTimeType;

            var longRanges = new Int64Range[dateTimeRanges.Length];
            for (var i = 0; i < dateTimeRanges.Length; i++)
            {
                longRanges[i] = ToInt64Range(dateTimeRanges[i], dateTimeType);
            }

            var valueType = fieldValueType as IIndexFacetValueType;
            var facet = new FacetLongField(field, longRanges, GetFacetField(field), isTaxonomyIndexed: valueType?.IsTaxonomyFaceted ?? false);

            _facetFields.Add(facet);

            return new LuceneFacetOperation(this);
        }

        private static Int64Range ToInt64Range(DateTimeOffsetRange range, DateTimeType? dateTimeType)
        {
            if (range.Min is { } originalMin && range.Max is { } originalMax
                && (originalMin.UtcTicks > originalMax.UtcTicks
                    || (originalMin.UtcTicks == originalMax.UtcTicks && !(range.MinInclusive && range.MaxInclusive))))
            {
                throw new ArgumentException($"The date range '{range.Label}' is empty.", nameof(range));
            }

            var min = long.MinValue;
            var minInclusive = true;
            var max = long.MaxValue;
            var maxInclusive = true;

            // Indexed dates are rounded down to the field's resolution, so each indexed value stands for a whole
            // resolution period, and a range includes every period it overlaps. A minimum always overlaps its own
            // period on coarse fields (even when exclusive, the rest of the period is after it); a maximum overlaps
            // its period unless it is exclusive and exactly on the period's start.
            var isCoarse = dateTimeType != null && dateTimeType.Resolution != DateResolution.MILLISECOND;

            if (range.Min is { } minValue)
            {
                min = dateTimeType?.ToIndexedTicks(minValue) ?? minValue.UtcTicks;
                minInclusive = range.MinInclusive || isCoarse || min != minValue.UtcTicks;
            }

            if (range.Max is { } maxValue)
            {
                max = dateTimeType?.ToIndexedTicks(maxValue) ?? maxValue.UtcTicks;
                maxInclusive = range.MaxInclusive || max != maxValue.UtcTicks;
            }

            if (min > max || (min == max && !(minInclusive && maxInclusive)))
            {
                // A non-empty range within a single millisecond that starts exclusively on its boundary
                max = min;
                minInclusive = maxInclusive = true;
            }

            return new Int64Range(range.Label, min, minInclusive, max, maxInclusive);
        }

        private string GetFacetField(string field)
        {
            if(_facetsConfig is null)
            {
                throw new InvalidOperationException("FacetsConfig not set. User a LuceneSearchQuery constructor with all parameters");
            }

            if (_facetsConfig.DimConfigs.ContainsKey(field))
            {
                return _facetsConfig.DimConfigs[field].IndexFieldName;
            }
            return ExamineFieldNames.DefaultFacetsName;
        }

    }
}
