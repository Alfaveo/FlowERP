# FlowERP

FlowERP is an operational ERP application built on Jetveo. Follow a sales case from a customer request through purchasing, stock, production and invoicing. The demo starts with a fictional workshop and a bike fitting job.

## Try it locally

Install Git and Docker with the Compose v2 plugin, using Linux containers. The build downloads the Jetveo CLI and SDK, .NET image and package dependencies. No cloud account, API key or database setup is required for the demo.

```sh
git clone https://github.com/Alfaveo/FlowERP.git
cd FlowERP
docker compose up --build -d --wait
```

Open [the local app](http://127.0.0.1:8890/) and select **Demo Owner**. The first build can take several minutes.

1. Open **Customers and suppliers** and find **Example Bikes**.
2. Open **Sales → Cases** and find **Bike fitting**, case **DEMO-0001**.
3. Open the case and inspect its customer. Try changing its name and refreshing the page.

This is a disposable development instance with a test sign-in and administrator permissions. Keep it on your own computer. Do not enter real information or expose the demo through a reverse proxy.

```sh
# Stop and keep this container
docker compose stop
docker compose start

# Remove this demo, including local edits, and start with the original sample
docker compose down
docker compose up -d --wait
```

## Develop with Jetveo

With the Jetveo CLI on your PATH, run these commands from the repository root. Stop the Docker demo first to free port 8890.

```sh
jv sdk install 0.43.0
jv --project app validate
jv --project app dev Demo.jvinstance
```

Open [localhost:8890](http://localhost:8890/). Use Ctrl+C to stop the server. See [installation and troubleshooting](INSTALL.md) and [the demo configuration](CONFIGURATION.md).

## Source map

| Path | Contents |
| --- | --- |
| [Project](app/FlowERP.jvproj) | SDK version, navigation, permissions and dependencies |
| [Local seed](app/Demo.jvinstance) | Test identity, example records and email override |
| [Data model](app/src/entities) | Jetveo entities |
| [Business logic](app/src/customcode) | C# domain services |
| [Commands](app/src/commands) | User actions |
| [Pages](app/src/listPages) | Lists and navigation into records |
| [Database baseline](app/src/migrations/initial.jvmigration) | Initial schema for a new database |

Read [Customization](CUSTOMIZATION.md) before extending the project. See also [Contributing](CONTRIBUTING.md), [Security](SECURITY.md) and [Changes](CHANGELOG.md).

## License

FlowERP is released under the [Apache License 2.0](LICENSE). Jetveo and third-party packages have their own terms. See [dependencies and bundled components](THIRD_PARTY.md).
