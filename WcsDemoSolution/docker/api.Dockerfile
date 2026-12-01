# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# 分层拷贝 csproj 以最大化依赖还原缓存命中
COPY src/WcsDemo.Contracts/WcsDemo.Contracts.csproj src/WcsDemo.Contracts/
COPY src/WcsDemo.Domain/WcsDemo.Domain.csproj src/WcsDemo.Domain/
COPY src/WcsDemo.Infrastructure/WcsDemo.Infrastructure.csproj src/WcsDemo.Infrastructure/
COPY src/WcsDemo.Wms/WcsDemo.Wms.csproj src/WcsDemo.Wms/
COPY src/WcsDemo.Wcs/WcsDemo.Wcs.csproj src/WcsDemo.Wcs/
COPY src/WcsDemoWebApi/WcsDemoWebApi.csproj src/WcsDemoWebApi/

RUN dotnet restore src/WcsDemoWebApi/WcsDemoWebApi.csproj

COPY src/WcsDemo.Contracts/ src/WcsDemo.Contracts/
COPY src/WcsDemo.Domain/ src/WcsDemo.Domain/
COPY src/WcsDemo.Infrastructure/ src/WcsDemo.Infrastructure/
COPY src/WcsDemo.Wms/ src/WcsDemo.Wms/
COPY src/WcsDemo.Wcs/ src/WcsDemo.Wcs/
COPY src/WcsDemoWebApi/ src/WcsDemoWebApi/

RUN dotnet publish src/WcsDemoWebApi/WcsDemoWebApi.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

COPY --from=build /app/publish .
RUN mkdir -p /app/logs && chown -R ${APP_UID}:${APP_UID} /app/logs

USER ${APP_UID}
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

HEALTHCHECK --interval=10s --timeout=5s --start-period=20s --retries=6 \
    CMD ["dotnet", "WcsDemoWebApi.dll", "--healthcheck", "http://127.0.0.1:8080/health"]

ENTRYPOINT ["dotnet", "WcsDemoWebApi.dll"]
