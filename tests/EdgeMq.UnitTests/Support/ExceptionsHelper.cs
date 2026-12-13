using System;
using System.Collections.Generic;

namespace EdgeMq.UnitTests.Support;

internal static class ExceptionsHelper
{
    internal static Exception? RecordException(Action action)
    {
        try
        {
            action();

            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    internal static IEnumerable<Exception> Flatten(Exception exception)
    {
        var pending = new Stack<Exception>([exception]);

        while (pending.Count > 0)
        {
            var current = pending.Pop();

            yield return current;

            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                {
                    pending.Push(inner);
                }

                continue;
            }

            if (current.InnerException is not null)
            {
                pending.Push(current.InnerException);
            }
        }
    }
}