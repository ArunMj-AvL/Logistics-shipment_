FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY global.json ./
COPY src/Logistics.Core/Logistics.Core.csproj src/Logistics.Core/
COPY src/Logistics.Web/Logistics.Web.csproj src/Logistics.Web/
RUN dotnet restore src/Logistics.Web/Logistics.Web.csproj
COPY src/Logistics.Core/ src/Logistics.Core/
COPY src/Logistics.Web/ src/Logistics.Web/
RUN dotnet publish src/Logistics.Web/Logistics.Web.csproj -c Release -o /out --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out ./
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "Logistics.Web.dll"]
