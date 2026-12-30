# Customize FlowERP

Start with the demo in a separate checkout. Change the sample case name in [Demo.jvinstance](app/Demo.jvinstance), rebuild the Docker demo and confirm the new name in Sales → Cases.

For an application change, follow a page in [listPages](app/src/listPages) to its [commands](app/src/commands) and the C# services in [customcode](app/src/customcode). Keep organization-specific rules in a separate feature or configuration. Check tenant scope on reads and writes. Hiding an action in the menu alone does not enforce permissions.

Preserve existing entity and field identifiers. For schema changes, add a new Jetveo migration using `jv --project app migration add` with a descriptive name. Review the operations and test them against a disposable database before sealing. Leave the initial migration intact.

Validate and build the demo after each change. Exercise both the changed workflow and a user who should be denied access. Keep private integrations, customer configuration and operational data out of your changes.
