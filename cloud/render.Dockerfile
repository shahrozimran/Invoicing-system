FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY cloud/FbrInvoicing.Api/FbrInvoicing.Api.csproj cloud/FbrInvoicing.Api/
RUN dotnet restore cloud/FbrInvoicing.Api/FbrInvoicing.Api.csproj
COPY cloud/FbrInvoicing.Api/ cloud/FbrInvoicing.Api/
COPY shared/ shared/
RUN dotnet publish cloud/FbrInvoicing.Api/FbrInvoicing.Api.csproj --configuration Release --no-restore --output /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app/publish ./
ENV ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_HTTP_PORTS=10000
EXPOSE 10000
USER $APP_UID
ENTRYPOINT ["dotnet", "FbrInvoicing.Api.dll"]
