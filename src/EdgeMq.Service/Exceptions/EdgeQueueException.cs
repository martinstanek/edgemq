using System;

namespace EdgeMq.Service.Exceptions;

public class EdgeQueueException : Exception
{
    public EdgeQueueException(string message) : base(message) { }

    public EdgeQueueException(string message, Exception innerException) : base(message, innerException) { }
}