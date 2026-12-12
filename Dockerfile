# =========================
# BUILD
# =========================
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build

WORKDIR /src

# Copiar el proyecto
COPY ["miportafolio.csproj", "./"]

# Restaurar dependencias
RUN dotnet restore "miportafolio.csproj"

# Copiar el código fuente
COPY . .

# Compilar y publicar
RUN dotnet publish "miportafolio.csproj" \
    -c Release \
    -o /app/publish \
    /p:UseAppHost=false


# =========================
# RUNTIME
# =========================
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final

WORKDIR /app

# Dependencias nativas y fuentes para QuestPDF en Linux
RUN apt-get update \
    && apt-get install -y --no-install-recommends libfontconfig1 fonts-liberation \
    && rm -rf /var/lib/apt/lists/*

# Copiar la aplicación compilada
COPY --from=build /app/publish .

# Iniciar API
ENTRYPOINT ["dotnet", "miportafolio.dll"]