using System.Collections.Generic;
using System.Text;

namespace EdgeMq.Service.Support;

internal static class MessageSize
{
    internal static ulong GetSizeBytes(string payload, IReadOnlyDictionary<string, string> headers)
    {
        var result = (ulong) Encoding.UTF8.GetByteCount(payload);

        foreach (var header in headers)
        {
            result += (ulong) Encoding.UTF8.GetByteCount(header.Key);
            result += (ulong) Encoding.UTF8.GetByteCount(header.Value);
        }

        return result;
    }
}