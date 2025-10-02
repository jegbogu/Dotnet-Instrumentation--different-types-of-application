<%@ Application Language="C#" %>
<%@ Import Namespace="System" %>
<%@ Import Namespace="System.Configuration" %>
<%@ Import Namespace="System.Data.SqlClient" %>
<%@ Import Namespace="System.Web" %>

<script runat="server">

// Read connection string and service name from Web.config
static string TelemetryConn()
{
    var cs = ConfigurationManager.AppSettings["Telemetry:SqlServer:ConnectionString"];
    if (!string.IsNullOrWhiteSpace(cs)) return cs;
    var cse = ConfigurationManager.ConnectionStrings["EDGE_DB"];
    return cse == null ? null : cse.ConnectionString;
}
static string ServiceName()
{
    var v = ConfigurationManager.AppSettings["Telemetry:ServiceName"];
    return string.IsNullOrWhiteSpace(v) ? "EdgeSoapAuthService" : v;
}

void Application_Start(object sender, EventArgs e)
{
    // MinimalRequestTelemetry is registered via <system.webServer><modules> in Web.config.
    // Nothing else to initialize here.
}

void Application_End(object sender, EventArgs e)
{
    // Nothing to dispose in the minimal approach.
}

void Application_Error(object sender, EventArgs e)
{
    // Optional: log unhandled exceptions as error rows so you have visibility.
    try
    {
        Exception ex = Server.GetLastError();
        if (ex == null) return;

        HttpContext ctx = HttpContext.Current;
        DateTime now = DateTime.UtcNow;

        string name = (ctx != null && ctx.Request != null ? (ctx.Request.HttpMethod ?? "ERR") + " " + (ctx.Request.Path ?? "(unknown)") : "ERR (unknown)");
        string ip   = (ctx != null && ctx.Request != null) ? ctx.Request.UserHostAddress : null;
        string host = Environment.MachineName;

        string cs = TelemetryConn();
        if (string.IsNullOrWhiteSpace(cs)) return;

        using (var conn = new SqlConnection(cs))
        {
            conn.Open();

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
IF OBJECT_ID('dbo.otel_spans','U') IS NULL
BEGIN
    CREATE TABLE dbo.otel_spans(
        trace_id            CHAR(32)       NULL,
        span_id             CHAR(16)       NULL,
        parent_span_id      CHAR(16)       NULL,
        error_message       NVARCHAR(MAX)  NULL,
        duration            NVARCHAR(32)   NULL,
        name                NVARCHAR(400)  NULL,
        kind                NVARCHAR(32)   NULL,
        start_time_utc      DATETIME2(3)   NULL,
        end_time_utc        DATETIME2(3)   NULL,
        status_code         INT            NULL,
        status              NVARCHAR(32)   NULL,
        otel_status_code    INT            NULL,
        status_message      NVARCHAR(MAX)  NULL,
        ip_address          NVARCHAR(64)   NULL,
        hostname            NVARCHAR(128)  NULL,
        service_name        NVARCHAR(128)  NULL,
        attributes_json     NVARCHAR(MAX)  NULL,
        resource_json       NVARCHAR(MAX)  NULL,
        events_count        INT            NULL,
        links_count         INT            NULL
    );
END;

INSERT INTO dbo.otel_spans
(trace_id, span_id, parent_span_id,
 error_message, duration,
 name, kind, start_time_utc, end_time_utc,
 status_code, status, otel_status_code, status_message,
 ip_address, hostname, service_name,
 attributes_json, resource_json, events_count, links_count)
VALUES
(NULL, NULL, NULL,
 @err, NULL,
 @name, 'server', @ts, @ts,
 500, 'error', NULL, NULL,
 @ip, @hn, @svc,
 NULL, NULL, 0, 0);";

                cmd.Parameters.AddWithValue("@err", ex.Message ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("@name", name ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("@ts", now);
                cmd.Parameters.AddWithValue("@ip", (object)ip ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@hn", host ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("@svc", ServiceName());

                cmd.ExecuteNonQuery();
            }
        }
    }
    catch
    {
        // Never let telemetry logging break the app.
    }
}

</script>
