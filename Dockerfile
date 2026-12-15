# Imagens da API (ADR 0011). Duas saídas do mesmo Dockerfile:
#   docker build -t mtgdecks-api .                          → a API (padrão, último estágio)
#   docker build --target migracoes -t mtgdecks-migracoes . → o bundle de migrations do EF Core
# Nenhum segredo entra na imagem: a connection string chega por variável de ambiente no docker compose.

ARG DOTNET_VERSION=10.0

# ---- build: restaura e publica -------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
WORKDIR /src

# Primeiro só o que define pacotes, para o restore ficar em cache enquanto o código muda.
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY .config/dotnet-tools.json .config/
COPY src/MtgDecks.Domain/MtgDecks.Domain.csproj src/MtgDecks.Domain/
COPY src/MtgDecks.Application/MtgDecks.Application.csproj src/MtgDecks.Application/
COPY src/MtgDecks.Infrastructure/MtgDecks.Infrastructure.csproj src/MtgDecks.Infrastructure/
COPY src/MtgDecks.Api/MtgDecks.Api.csproj src/MtgDecks.Api/
RUN dotnet restore src/MtgDecks.Api/MtgDecks.Api.csproj

COPY src/ src/
RUN dotnet publish src/MtgDecks.Api/MtgDecks.Api.csproj --no-restore -c Release -o /out/api /p:UseAppHost=false

# Pasta das chaves do Data Protection, já com o dono certo: o volume do compose herda a permissão dela.
RUN mkdir -p /out/chaves

# ---- bundle de migrations ------------------------------------------------------------------------
FROM build AS migracoes-build
ARG TARGETARCH
# O bundle carrega o Program da API, que exige a connection string. Na hora de gerar, uma fictícia sem senha
# basta (nada se conecta ao banco); a de verdade chega quando o bundle roda.
RUN dotnet tool restore \
    && case "$TARGETARCH" in arm64) rid=linux-arm64 ;; *) rid=linux-x64 ;; esac \
    && dotnet restore src/MtgDecks.Api/MtgDecks.Api.csproj --runtime "$rid" \
    && ConnectionStrings__MtgDecks="Server=localhost;Database=mtgdecks;User=build" \
       dotnet tool run dotnet-ef migrations bundle \
         --project src/MtgDecks.Infrastructure --startup-project src/MtgDecks.Api \
         --configuration Release --runtime "$rid" --self-contained --output /out/efbundle

FROM mcr.microsoft.com/dotnet/runtime-deps:${DOTNET_VERSION}-noble-chiseled-extra AS migracoes
COPY --from=migracoes-build /out/efbundle /app/efbundle
USER $APP_UID
# Lê a connection string de ConnectionStrings__MtgDecks e aplica só as migrations pendentes.
ENTRYPOINT ["/app/efbundle"]

# ---- API (padrão) --------------------------------------------------------------------------------
# chiseled: sem shell nem gerenciador de pacotes, roda como usuário não-root (app). "extra" traz o ICU,
# necessário para a normalização Unicode dos nomes de usuário (ADR 0007).
FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION}-noble-chiseled-extra AS api
WORKDIR /app
COPY --from=build /out/api .
COPY --from=build --chown=$APP_UID:$APP_UID /out/chaves /var/lib/mtgdecks/chaves
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DataProtection__KeysPath=/var/lib/mtgdecks/chaves
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "MtgDecks.Api.dll"]
