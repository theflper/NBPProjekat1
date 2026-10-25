FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

COPY TerenSimulatorApi/TerenSimulatorApi.csproj TerenSimulatorApi/
RUN dotnet restore TerenSimulatorApi/TerenSimulatorApi.csproj

COPY TerenSimulatorApi/ TerenSimulatorApi/
RUN dotnet publish TerenSimulatorApi/TerenSimulatorApi.csproj \
    --configuration Release \
    --output /app/publish \
    --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "TerenSimulatorApi.dll"]
