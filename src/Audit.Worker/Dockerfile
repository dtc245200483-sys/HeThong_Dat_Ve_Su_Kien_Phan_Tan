FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/Ticket.Shared/Ticket.Shared.csproj src/Ticket.Shared/
COPY src/Audit.Worker/Audit.Worker.csproj src/Audit.Worker/
RUN dotnet restore src/Audit.Worker/Audit.Worker.csproj

COPY src/Ticket.Shared/ src/Ticket.Shared/
COPY src/Audit.Worker/ src/Audit.Worker/
RUN dotnet publish src/Audit.Worker/Audit.Worker.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Audit.Worker.dll"]
