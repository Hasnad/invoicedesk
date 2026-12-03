# syntax=docker/dockerfile:1@sha256:572cebbc2b15e6f84c077742952674889cb63cd5e9b80abdffcbe587b6f19183
FROM mcr.microsoft.com/dotnet/sdk:10.0.404@sha256:cf3f65c82e25016f002204a1940137934f5a368b4fa7084b6b744b08a4832eff AS build
WORKDIR /src
COPY global.json Directory.Build.props InvoiceDesk.sln ./
COPY src/InvoiceDesk/ src/InvoiceDesk/
COPY samples/ samples/
# Razor source discovery affects framework asset references in the lock file.
RUN dotnet restore src/InvoiceDesk/InvoiceDesk.csproj --locked-mode
RUN dotnet publish src/InvoiceDesk/InvoiceDesk.csproj --no-restore -c Release -o /out /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15@sha256:446dbac5f41166b69462c29c109999b5bfc893993c4fe112cfe4a25e953272c5 AS runtime
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080 InvoiceDesk__DataDirectory=/data
RUN mkdir -p /data && chown app:app /data
COPY --from=build --chown=app:app /out .
USER app
EXPOSE 8080
HEALTHCHECK --interval=10s --timeout=7s --start-period=30s --retries=6 CMD ["dotnet", "InvoiceDesk.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "InvoiceDesk.dll"]
