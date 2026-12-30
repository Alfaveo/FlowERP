# Demo configuration

[Demo.jvinstance](app/Demo.jvinstance) creates the fictional **Example Workshop** tenant (DEMO), an owner, a customer, a service and a sales case. It selects English and EUR. Test sign-in uses the identity picker. The example password in the file is public. Do not reuse it.

The seed creates tenant membership separately from the instance administrator claim. When testing access controls, give each test user only the membership needed for the scenario. The owner account is unsuitable for testing a restricted role.

Email override redirects messages to a local sink address on port 2881. No SMTP receiver is included. Sending mail may fail locally. External partner connections, AI services, payment processing and cloud accounts are not configured. Example endpoints ending in `.invalid` are placeholders.

## Before a separate deployment

Create your own instance and empty database, configure authentication and assign roles. Never deploy the demo instance or its test users. Configure your own secrets through the deployment environment, restrict allowed integration hosts and check email delivery with a controlled mailbox. Verify tenant separation, backups and restoration before using business data. The included baseline targets new installations only.
