# Build from the repository root:  docker build -f samples/MedIO.Mllp.Worker/Dockerfile -t medio-mllp-worker .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
COPY samples/MedIO.Mllp.Worker/ samples/MedIO.Mllp.Worker/
RUN dotnet publish samples/MedIO.Mllp.Worker -c Release -o /app --nologo

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS final
WORKDIR /app
COPY --from=build /app .
# The base image already provides the non-root user "app" (UID 1654); 2575 is above 1024, so no extra privileges are needed.
USER $APP_UID
ENV DOTNET_ENVIRONMENT=Production
EXPOSE 2575
ENTRYPOINT ["dotnet", "MedIO.Mllp.Worker.dll"]
