# Local installation

## Docker

Use Docker Compose v2 in Linux container mode. Reserve port 8890. From the project root run `docker compose up --build -d --wait`. The app and a TCP gateway start as separate, unprivileged containers. The app has an internal Docker network. Only the gateway publishes a port, bound to 127.0.0.1.

To check startup, run the following commands.

```sh
docker compose ps
docker compose logs --tail 50 demo
curl -fsS http://127.0.0.1:8890/probe
```

The demo service should be healthy. If the gateway has not started yet, check the demo logs. If port 8890 is busy, stop the other local development instance or change only the host port in the Compose mapping. Keep the loopback binding.

The build needs access to Microsoft Container Registry, Ubuntu package mirrors, Jetveo and NuGet. Runtime integrations that need internet access are unavailable in the isolated demo. Docker builds copy the application into the image. Rebuild after source edits. There is no persistent volume. Recreating the container discards the demo database.

## Jetveo CLI

The Dockerfile contains the complete Linux setup. For an existing Jetveo development environment, use the SDK pinned by the project. The demo was tested with CLI 0.26.0 and SDK 0.43.0. You can also install the CLI on Linux using the Jetveo installer. Review the script before running it.

```sh
curl -fsSL https://sdk.jetveo.io/install.sh -o install-jetveo.sh
JV_VERSION=0.26.0 sh install-jetveo.sh
export PATH="$HOME/.jetveo/bin:$PATH"
jv --version
jv sdk install 0.43.0
jv --project app validate --severity Warning
jv --project app dev Demo.jvinstance --no-start
jv --project app dev Demo.jvinstance --no-build
```

The two last commands separate compilation from startup. After changing code, run `jv --project app dev Demo.jvinstance` to build and start in one step. The native process uses your machine's networking. Use Docker for network isolation.

For a fresh native demo, stop the instance and use a clean checkout. Do not copy the generated `.jetveo` directory between projects.
