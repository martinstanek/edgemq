using System;
using EdgeMq.Api.Configuration;
using EdgeMq.Service.Configuration;

namespace EdgeMq.Api.Mapping;

public static class Mapper
{
    extension(QueueApiFailureMode failureMode)
    {
        public StoreFailureMode ToFailureMode()
        {
            switch (failureMode)
            {
                case QueueApiFailureMode.Fail:
                    return StoreFailureMode.ThrowException;
                case  QueueApiFailureMode.Ignore:
                    return StoreFailureMode.Ignore;
                default:
                    throw new ArgumentOutOfRangeException(nameof(failureMode), failureMode, null);
            }
        }
    }
}