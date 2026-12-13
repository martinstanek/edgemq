using System;
using System.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace EdgeMq.UnitTests.Support;

internal sealed class RequestBodyCounter : IStartupFilter
{
    private long _bytesRead;

    public long BytesRead => Interlocked.Read(ref _bytesRead);

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                context.Request.Body = new CountingReadStream(context.Request.Body, this);

                await nextMiddleware();
            });

            next(app);
        };
    }

    internal void Add(int count)
    {
        Interlocked.Add(ref _bytesRead, count);
    }
}