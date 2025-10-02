# Dotnet-Instrumentation--different-types-of-applicationEdge .NET Instrumentation Examples

This repository contains different types of .NET applications and demonstrates how to instrument them using OpenTelemetry to capture telemetry data and push it into a database.

The structure shows multiple approaches, including raw configurations, instrumented configs, and precompiled services.

📂 Repository Structure
EdgeSoapAuthServiceWhenPrecompiled/
  ├── App_Code/
  ├── App_Data/
  ├── bin/
  ├── AuthService.asmx
  ├── global.asax
  ├── instrumentation-noAppcode-noAppData.txt
  ├── instrumentation.txt
  ├── Web.config
instrumented config/
  ├── instrumentation.txt
  ├── MinimalRequestTelemetry.dll
  ├── web.config
New config files_26_09_25/
  ├── web.config_2
  ├── web.config_3
  ├── web.config_4
raw config/
  ├── (original baseline configs)
EdgeDotNetApp_fixed.zip
EdgeDotNetApp_Startup.zip
EdgeSoapAuthService.zip
WebApplication2.zip

🔧 What’s Inside

EdgeSoapAuthServiceWhenPrecompiled
A sample SOAP-based .NET application, precompiled, showing where to apply instrumentation.

instrumented config
Contains OpenTelemetry instrumentation samples:

instrumentation.txt – config rules

MinimalRequestTelemetry.dll – lightweight telemetry DLL for request tracking

web.config – modified config to enable telemetry

New config files_26_09_25
Alternative instrumented web.config examples (versions 2–4) for testing different setups.

raw config
Baseline/original configs (before instrumentation). Useful for comparison.

.zip archives
Contain multiple .NET app variations (EdgeDotNetApp, EdgeSoapAuthService, WebApplication2) that can be unzipped, modified, and instrumented.

📡 Instrumentation with OpenTelemetry

The instrumentation examples here focus on capturing:

Request telemetry (incoming API/ASMX calls)

Error & dependency telemetry

Custom traces & metrics

Export to database (via OpenTelemetry exporters or ADO.NET sinks)

Steps to Instrument a .NET Application

Add Telemetry DLLs
Place MinimalRequestTelemetry.dll (or equivalent OpenTelemetry assemblies) in the bin/ folder.

Modify web.config
Update with handlers/modules for telemetry:

<configuration>
  <system.webServer>
    <modules>
      <add name="TelemetryModule" type="MinimalRequestTelemetry.RequestModule, MinimalRequestTelemetry" />
    </modules>
  </system.webServer>
</configuration>


Enable Exporter
Configure OpenTelemetry to export data to your chosen DB (e.g., SQL Server, PostgreSQL, or Snowflake).

Example snippet:

var tracerProvider = Sdk.CreateTracerProviderBuilder()
    .AddAspNetInstrumentation()
    .AddHttpClientInstrumentation()
    .AddSqlClientInstrumentation()
    .AddOtlpExporter(opt =>
    {
        opt.Endpoint = new Uri("http://localhost:4317"); // or DB sink
    })
    .Build();


Compare Configs
Use raw config as the baseline, and check instrumented config or New config files_26_09_25 for applied changes.

🚀 How to Run

Clone this repo:

git clone https://github.com/<your-org>/<repo-name>.git


Unzip one of the .zip sample apps.

Deploy locally (IIS Express, Kestrel, or IIS).

Swap in an instrumented web.config from the provided examples.

Verify telemetry is exported:

Database: Check telemetry tables

Console/OTLP: View traces using otel-cli or Jaeger

📘 Notes

Multiple instrumentation configs are provided to test different scenarios.

Always validate with your target database and adjust exporter connection strings.

This repo focuses on .NET Framework (ASMX/ASP.NET apps) but principles apply to .NET Core/5/6+ as well.

✅ Use Cases

Monitoring legacy .NET SOAP services

Instrumenting .NET web apps with OpenTelemetry

Exporting request & dependency telemetry into a database for analysis

📄 License

MIT License – free to use, modify, and distribute.

