using System;

namespace Examine.Search
{
    /// <summary>
    /// Represents a range over <see cref="DateTimeOffset"/> values.
    /// </summary>
    /// <remarks>
    /// A <c>null</c> <see cref="Min"/> or <see cref="Max"/> makes the range open-ended on that side.
    /// </remarks>
    public readonly struct DateTimeOffsetRange
    {
        /// <inheritdoc/>
        public DateTimeOffsetRange(string label, DateTimeOffset? min, bool minInclusive, DateTimeOffset? max, bool maxInclusive)
        {
            Label = label;
            Min = min;
            MinInclusive = minInclusive;
            Max = max;
            MaxInclusive = maxInclusive;
        }

        /// <summary>
        /// Label that identifies this range.
        /// </summary>
        public string Label { get; }

        /// <summary>
        /// Minimum, or <c>null</c> for no lower bound.
        /// </summary>
        public DateTimeOffset? Min { get; }

        /// <summary>
        /// True if the minimum value is inclusive.
        /// </summary>
        public bool MinInclusive { get; }

        /// <summary>
        /// Maximum, or <c>null</c> for no upper bound.
        /// </summary>
        public DateTimeOffset? Max { get; }

        /// <summary>
        /// True if the maximum value is inclusive.
        /// </summary>
        public bool MaxInclusive { get; }
    }
}
