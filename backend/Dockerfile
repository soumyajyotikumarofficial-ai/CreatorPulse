FROM mcr.microsoft.com/dotnet/sdk:10.0-preview AS build
WORKDIR /src
COPY . .
RUN dotnet restore CreatorPulse.slnx
RUN dotnet publish src/CreatorPulse.API/CreatorPulse.API.csproj -c Release -o /app/publish
FROM mcr.microsoft.com/dotnet/aspnet:10.0-preview AS final
WORKDIR /app
COPY --from=build /app/publish .
EXPOSE 8080
ENTRYPOINT ["dotnet","CreatorPulse.API.dll"]
