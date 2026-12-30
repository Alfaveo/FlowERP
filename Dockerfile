FROM mcr.microsoft.com/dotnet/sdk:10.0 AS tools
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 HOME=/home/app PATH="/home/app/.jetveo/bin:${PATH}"
WORKDIR /workspace
RUN chown app:app /workspace
USER app
RUN curl -fsSL --retry 3 https://sdk.jetveo.io/install.sh -o /tmp/install.sh && JV_VERSION=0.26.0 sh /tmp/install.sh && jv sdk install 0.43.0
USER root
RUN apt-get update && apt-get install -y --no-install-recommends socat && rm -rf /var/lib/apt/lists/*
USER app
FROM tools AS gateway
ENTRYPOINT ["socat", "TCP-LISTEN:8080,fork,reuseaddr", "TCP:demo:8080"]
FROM tools AS demo
COPY --chown=app:app app/ /workspace/app/
RUN jv --project app dev Demo.jvinstance --no-start
EXPOSE 8080
CMD ["sh", "-ec", "socat TCP-LISTEN:8080,fork,reuseaddr TCP:127.0.0.1:8890 & exec jv --project app dev Demo.jvinstance --no-build"]
