FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/Forebill.Core src/Forebill.Core
COPY src/Forebill.Cli src/Forebill.Cli
RUN dotnet publish src/Forebill.Cli -c Release -o /app

FROM mcr.microsoft.com/dotnet/runtime:10.0
RUN apt-get update && apt-get install -y --no-install-recommends git && rm -rf /var/lib/apt/lists/*
COPY --from=build /app /app
ENV PATH="/app:${PATH}"
WORKDIR /code
ENTRYPOINT ["forebill"]
