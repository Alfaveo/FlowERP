# Dependencies and bundled components

The application requires Jetveo. The Jetveo CLI, SDK and runtime are separate software distributed by Jetveo under their own terms. The Docker build downloads them. The .NET SDK image and Ubuntu packages, including socat, are obtained from their respective distributors.

The repository includes two compiled Alfaveo integration clients in [app/assemblies](app/assemblies), `Alfaveo.FlowErp.Client.dll` and `Alfaveo.FaktApp.Client.dll`. The application references their types at build time. Their source projects are not included. These distribution builds omit debugging information and use placeholder addresses where a service endpoint was embedded. Configure your own service endpoints for integration work.

[FlowERP.jvlock](app/FlowERP.jvlock) lists the resolved NuGet dependencies and content hashes. Each package retains its own license. Refer to its NuGet page for the license text and notices.

- [BouncyCastle.Cryptography 2.7.0](https://www.nuget.org/packages/BouncyCastle.Cryptography/2.7.0)
- [ExcelDataReader 3.9.0](https://www.nuget.org/packages/ExcelDataReader/3.9.0)
- [MailKit 4.18.2](https://www.nuget.org/packages/MailKit/4.18.2)
- [Microsoft.Bcl.Cryptography 10.0.16](https://www.nuget.org/packages/Microsoft.Bcl.Cryptography/10.0.16)
- [Microsoft.Identity.Client 4.92.0](https://www.nuget.org/packages/Microsoft.Identity.Client/4.92.0)
- [Microsoft.IdentityModel.Abstractions 8.23.0](https://www.nuget.org/packages/Microsoft.IdentityModel.Abstractions/8.23.0)
- [MimeKit 4.18.2](https://www.nuget.org/packages/MimeKit/4.18.2)
- [QRCoder 1.6.0](https://www.nuget.org/packages/QRCoder/1.6.0)
- [System.Diagnostics.DiagnosticSource 10.0.14](https://www.nuget.org/packages/System.Diagnostics.DiagnosticSource/10.0.14)
- [System.Formats.Asn1 10.0.14](https://www.nuget.org/packages/System.Formats.Asn1/10.0.14)
- [System.Security.Cryptography.Pkcs 10.0.14](https://www.nuget.org/packages/System.Security.Cryptography.Pkcs/10.0.14)
