FROM mcr.microsoft.com/dotnet/runtime-deps:10.0-noble-chiseled
EXPOSE 2323
ENV ASPNETCORE_HTTP_PORTS=2323
USER root

WORKDIR /app
COPY . .

ENTRYPOINT ["./EdgeMq.Api"]
