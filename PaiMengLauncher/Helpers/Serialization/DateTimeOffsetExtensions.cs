/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace PaiMengLauncher.Helpers.Serialization
{
    public static class DateTimeOffsetExtensions
    {
        public static DateTimeOffset AdjustOffsetOnly(this DateTimeOffset dateTimeOffset, TimeSpan offset)
        {
            return new DateTimeOffset(dateTimeOffset.DateTime, offset);
        }
    }
}