# Obraz workera Fabryki poprawek: dotnet SDK 10 + git + runtime Copilot w trybie serwera TCP.
# Wersja runtime musi odpowiadać pakietowi Microsoft.Copilot.SDK (build/Microsoft.Copilot.SDK.props -> CopilotCliVersion).
FROM mcr.microsoft.com/dotnet/sdk:10.0

ARG COPILOT_CLI_VERSION=1.0.123

ENV DEBIAN_FRONTEND=noninteractive \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 \
    COPILOT_HOME=/home/worker/.copilot

RUN apt-get update \
    && apt-get install -y --no-install-recommends git socat ca-certificates curl bubblewrap slirp4netns iproute2 iptables util-linux \
    && rm -rf /var/lib/apt/lists/*

# Runtime Copilot: archiwum z wydania GitHub, zweryfikowane sumą SHA256 z SHA256SUMS.txt.
RUN set -eux; \
    file="github-copilot-${COPILOT_CLI_VERSION}-linux-x64.tgz"; \
    base_url="https://github.com/github/copilot-cli/releases/download/v${COPILOT_CLI_VERSION}"; \
    curl -fsSL -o "/tmp/${file}" "${base_url}/${file}"; \
    curl -fsSL -o /tmp/SHA256SUMS.txt "${base_url}/SHA256SUMS.txt"; \
    (cd /tmp && grep " ${file}\$" SHA256SUMS.txt | sha256sum -c -); \
    mkdir -p /opt/copilot; \
    tar -xzf "/tmp/${file}" -C /opt/copilot --strip-components=1; \
    chmod +x /opt/copilot/prebuilds/linux-x64/copilot-runtime; \
    ln -s /opt/copilot/prebuilds/linux-x64/copilot-runtime /usr/local/bin/copilot-runtime; \
    rm -f "/tmp/${file}" /tmp/SHA256SUMS.txt

RUN useradd --create-home --uid 1001 --shell /bin/bash worker \
    && mkdir -p /work /seed /home/worker/.copilot \
    && chown -R worker:worker /work /seed /home/worker

COPY --chmod=0755 entrypoint.sh /usr/local/bin/entrypoint.sh
RUN sed -i 's/\r$//' /usr/local/bin/entrypoint.sh

USER worker

# Jedyne źródło pakietów: proxy pakietów jak na hoście (bez api.nuget.org). Plik użytkownika obowiązuje też w bramce dotnet test.
COPY --chown=worker:worker NuGet.Config /home/worker/.nuget/NuGet/NuGet.Config

# Rozgrzanie cache NuGet z tego samego feedu (build obrazu ma bezpośredni dostęp do sieci; kontener workera już nie).
COPY --chown=worker:worker warmup/Warmup.csproj /tmp/warmup/Warmup.csproj
RUN dotnet restore /tmp/warmup/Warmup.csproj \
    && rm -rf /tmp/warmup

WORKDIR /work
EXPOSE 4321
ENTRYPOINT ["/usr/local/bin/entrypoint.sh"]
