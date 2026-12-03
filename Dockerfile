# Build GrandNode 2.4.1 with the BTCPayServer plugin from this repository.
# Mirrors the official grandnode2 Dockerfile (sdk:10.0.301 matches the
# core global.json pin): build modules and plugins, then publish Grand.Web
# which collects their outputs from its Modules/ and Plugins/ folders.
FROM mcr.microsoft.com/dotnet/sdk:10.0.301 AS build-env
WORKDIR /app

RUN apt-get update && apt-get install -y --no-install-recommends git && rm -rf /var/lib/apt/lists/*
RUN git clone --depth 1 --branch 2.4.1 https://github.com/grandnode/grandnode2.git /app

COPY . /app/src/Plugins/Payments.BTCPayServer/
RUN rm -rf /app/src/Plugins/Payments.BTCPayServer/.git

RUN for module in /app/src/Modules/*; do \
      dotnet build "$module" -c Release; \
    done
RUN for plugin in /app/src/Plugins/*; do \
      dotnet build "$plugin" -c Release; \
    done
RUN dotnet publish /app/src/Web/Grand.Web/Grand.Web.csproj -c Release -o /app/build/release

FROM mcr.microsoft.com/dotnet/aspnet:10.0
RUN apt-get update && apt-get upgrade -y && rm -rf /var/lib/apt/lists/*
EXPOSE 8080
WORKDIR /app
COPY --from=build-env /app/build/release .
RUN mkdir -p /app/media && chown -R app:app /app/App_Data /app/wwwroot /app/Plugins /app/media
USER app
ENTRYPOINT ["dotnet", "Grand.Web.dll"]
