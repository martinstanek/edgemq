using System;

namespace EdgeMq.Service.Exceptions;

public sealed class EdgeQueueFaultedException(string message, Exception innerException)
    : EdgeQueueException(message, innerException);