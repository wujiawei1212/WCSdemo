FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/WcsDemo.Contracts/WcsDemo.Contracts.csproj src/WcsDemo.Contracts/
COPY src/WcsDemo.DeviceSimulator/WcsDemo.DeviceSimulator.csproj src/WcsDemo.DeviceSimulator/

RUN dotnet restore src/WcsDemo.DeviceSimulator/WcsDemo.DeviceSimulator.csproj

COPY src/WcsDemo.Contracts/ src/WcsDemo.Contracts/
COPY src/WcsDemo.DeviceSimulator/ src/WcsDemo.DeviceSimulator/

RUN dotnet publish src/WcsDemo.DeviceSimulator/WcsDemo.DeviceSimulator.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
WORKDIR /app

COPY --from=build /app/publish .
RUN mkdir -p /app/state && chown -R ${APP_UID}:${APP_UID} /app/state
USER ${APP_UID}

ENV Simulator__ListenAddress=0.0.0.0
ENV Simulator__Layout__Type=Api
ENV Simulator__Layout__EndpointUrl=http://api:8080/api/v1/layouts/simulator
ENV Simulator__StatePersistence__Enabled=true
ENV Simulator__StatePersistence__FilePath=/app/state/simulator-state.json

ENTRYPOINT ["dotnet", "WcsDemo.DeviceSimulator.dll"]
