using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.FlimmerTools.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.FlimmerTools.Api;

/// <summary>Start body.</summary>
public class StartRequest
{
    /// <summary>Gets or sets the tool (file name).</summary>
    public string Tool { get; set; } = string.Empty;

    /// <summary>Gets or sets the input (arguments).</summary>
    public string? Input { get; set; }

    /// <summary>Gets or sets the target folder index.</summary>
    public int Target { get; set; } = -1;

    /// <summary>Gets or sets the console width.</summary>
    public int Cols { get; set; }

    /// <summary>Gets or sets the console height.</summary>
    public int Rows { get; set; }
}

/// <summary>Keyboard input body.</summary>
public class InputRequest
{
    /// <summary>Gets or sets the typed text.</summary>
    public string Data { get; set; } = string.Empty;
}

/// <summary>Console size body.</summary>
public class ResizeRequest
{
    /// <summary>Gets or sets the width.</summary>
    public int Cols { get; set; }

    /// <summary>Gets or sets the height.</summary>
    public int Rows { get; set; }
}

/// <summary>Web interface body.</summary>
public class WebRequest
{
    /// <summary>Gets or sets the port (0 = hide).</summary>
    public int Port { get; set; }
}

/// <summary>Flimmer Werkzeuge API. Everything except the console assets and the web pass-through needs an admin.</summary>
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("FlimmerTools")]
public class ToolsController : ControllerBase
{
    private static readonly string[] Assets = { "xterm.js", "xterm.css", "addon-fit.js", "LICENSE-xterm.txt" };
    private readonly ToolScanner _scanner;
    private readonly RunManager _runs;
    private readonly WebProxy _proxy;

    /// <summary>Initializes a new instance of the <see cref="ToolsController"/> class.</summary>
    /// <param name="scanner">Tool scanner.</param>
    /// <param name="runs">Run manager.</param>
    /// <param name="proxy">Web pass-through.</param>
    public ToolsController(ToolScanner scanner, RunManager runs, WebProxy proxy)
    {
        _scanner = scanner;
        _runs = runs;
        _proxy = proxy;
    }

    /// <summary>Lists tools and target folders.</summary>
    /// <returns>Tools, folders, system.</returns>
    [HttpGet("Tools")]
    public ActionResult GetTools()
    {
        var folder = ToolScanner.Folder();
        var cfg = Plugin.Instance?.Configuration;
        var targets = (cfg?.Targets ?? Array.Empty<Configuration.TargetFolder>())
            .Select((t, i) => new { index = i, name = t.Name, path = t.Path, exists = !string.IsNullOrWhiteSpace(t.Path) && Directory.Exists(t.Path.Trim()) });
        var tools = _scanner.Scan().Select(t => new { id = t.Id, name = t.Name, kind = t.Kind, problem = t.Problem, size = t.Size, modified = t.Modified });
        var (ffmpegPath, ffmpegSource) = _runs.FfmpegForTools();
        return Ok(new
        {
            folder,
            folderExists = Directory.Exists(folder),
            defaultFolder = Path.Combine(Plugin.Instance?.DataPath ?? string.Empty, "flimmer-werkzeuge"),
            system = ToolScanner.IsWindows ? "Windows" : System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX) ? "macOS" : "Linux",
            version = typeof(Plugin).Assembly.GetName().Version?.ToString(),
            ffmpeg = ffmpegPath,
            ffmpegSource,
            catchFolder = CatchFolderMover.Effective(cfg),
            defaultCatchFolder = CatchFolderMover.DefaultPath(),
            tools,
            targets
        });
    }

    /// <summary>Lists the runs.</summary>
    /// <returns>Runs, newest first.</returns>
    [HttpGet("Runs")]
    public ActionResult GetRuns() => Ok(_runs.List().Select(Dto));

    /// <summary>Starts a tool.</summary>
    /// <param name="body">Tool, input, target folder.</param>
    /// <returns>The run.</returns>
    [HttpPost("Runs")]
    public ActionResult StartRun([FromBody] StartRequest body)
    {
        try
        {
            return Ok(Dto(_runs.Start(body.Tool, body.Input, body.Target, body.Cols, body.Rows)));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return BadRequest(new { error = "Zielordner nicht nutzbar: " + ex.Message });
        }
    }

    /// <summary>Gets console output from an offset (waits up to 20 s for new output).</summary>
    /// <param name="id">Run id.</param>
    /// <param name="from">Offset.</param>
    /// <param name="wait">Wait for new output.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Output chunk and state.</returns>
    [HttpGet("Runs/{id}/Output")]
    public async Task<ActionResult> GetOutput([FromRoute] string id, [FromQuery] long from = 0, [FromQuery] bool wait = false, CancellationToken ct = default)
    {
        var run = _runs.Get(id);
        if (run == null)
        {
            return NotFound();
        }

        (long start, byte[] data) chunk;
        try
        {
            chunk = await run.ReadAsync(from, wait ? TimeSpan.FromSeconds(20) : TimeSpan.Zero, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new EmptyResult();
        }

        return Ok(new
        {
            from = chunk.start,
            to = chunk.start + chunk.data.Length,
            end = run.End,
            data = Convert.ToBase64String(chunk.data),
            truncated = chunk.start > from,
            run = Dto(run)
        });
    }

    /// <summary>Sends keyboard input.</summary>
    /// <param name="id">Run id.</param>
    /// <param name="body">Typed text.</param>
    /// <returns>No content.</returns>
    [HttpPost("Runs/{id}/Input")]
    public ActionResult Input([FromRoute] string id, [FromBody] InputRequest body)
    {
        var run = _runs.Get(id);
        if (run == null)
        {
            return NotFound();
        }

        RunManager.Write(run, body.Data);
        return NoContent();
    }

    /// <summary>Changes the console size.</summary>
    /// <param name="id">Run id.</param>
    /// <param name="body">Size.</param>
    /// <returns>No content.</returns>
    [HttpPost("Runs/{id}/Resize")]
    public ActionResult Resize([FromRoute] string id, [FromBody] ResizeRequest body)
    {
        var run = _runs.Get(id);
        if (run == null)
        {
            return NotFound();
        }

        if (run.State == "running")
        {
            run.Process?.Resize(body.Cols, body.Rows);
        }

        return NoContent();
    }

    /// <summary>Stops a run (and the programs it started).</summary>
    /// <param name="id">Run id.</param>
    /// <returns>No content.</returns>
    [HttpPost("Runs/{id}/Stop")]
    public ActionResult Stop([FromRoute] string id)
    {
        var run = _runs.Get(id);
        if (run == null)
        {
            return NotFound();
        }

        RunManager.Stop(run);
        return NoContent();
    }

    /// <summary>Removes a finished run from the list.</summary>
    /// <param name="id">Run id.</param>
    /// <returns>No content.</returns>
    [HttpDelete("Runs/{id}")]
    public ActionResult Remove([FromRoute] string id) => _runs.Remove(id) ? NoContent() : BadRequest(new { error = "Läuft noch oder unbekannt." });

    /// <summary>Lists the ports the run's programs listen on.</summary>
    /// <param name="id">Run id.</param>
    /// <returns>Ports.</returns>
    [HttpGet("Runs/{id}/Ports")]
    public ActionResult Ports([FromRoute] string id)
    {
        var run = _runs.Get(id);
        if (run == null)
        {
            return NotFound();
        }

        var ports = run.State == "running" && run.Process != null ? PortFinder.ListeningPorts(run.Process.Pid) : Array.Empty<int>();
        return Ok(new { ports, webPort = run.WebPort });
    }

    /// <summary>Shows (or hides) the web interface on a port of this run.</summary>
    /// <param name="id">Run id.</param>
    /// <param name="body">Port, 0 = hide.</param>
    /// <returns>Address of the web interface (relative to the server).</returns>
    [HttpPost("Runs/{id}/Web")]
    public ActionResult Web([FromRoute] string id, [FromBody] WebRequest body)
    {
        var run = _runs.Get(id);
        if (run == null)
        {
            return NotFound();
        }

        if (body.Port <= 0)
        {
            run.WebPort = null;
            return Ok(new { url = (string?)null });
        }

        if (body.Port > 65535)
        {
            return BadRequest(new { error = "Ungültiger Port." });
        }

        run.WebPort = body.Port;
        return Ok(new { url = "FlimmerTools/Web/" + run.Id + "/" + run.WebSecret + "/", port = body.Port });
    }

    /// <summary>Console files (xterm.js, MIT). Public, they hold no data.</summary>
    /// <param name="name">File name.</param>
    /// <returns>The file.</returns>
    [AllowAnonymous]
    [HttpGet("Assets/{name}")]
    public ActionResult Asset([FromRoute] string name)
    {
        if (!Assets.Contains(name, StringComparer.Ordinal))
        {
            return NotFound();
        }

        var stream = typeof(Plugin).Assembly.GetManifestResourceStream(typeof(Plugin).Namespace + ".Assets." + name);
        if (stream == null)
        {
            return NotFound();
        }

        var type = name.EndsWith(".js", StringComparison.Ordinal) ? "text/javascript" : name.EndsWith(".css", StringComparison.Ordinal) ? "text/css" : "text/plain";
        Response.Headers.CacheControl = "public, max-age=86400";
        return File(stream, type + "; charset=utf-8");
    }

    /// <summary>The web interface of a running tool, passed through. The secret in the address is the access check.</summary>
    /// <param name="runId">Run id.</param>
    /// <param name="secret">Secret of the run.</param>
    /// <param name="path">Path inside the program's web interface.</param>
    /// <returns>Task.</returns>
    [AllowAnonymous]
    [AcceptVerbs("GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS")]
    [Route("Web/{runId}/{secret}/{**path}")]
    [ApiExplorerSettings(IgnoreApi = true)]
    public async Task WebPassThrough([FromRoute] string runId, [FromRoute] string secret, [FromRoute] string? path)
    {
        var run = _runs.Get(runId);
        if (run == null || run.WebPort == null || run.State != "running"
            || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(secret), Encoding.ASCII.GetBytes(run.WebSecret)))
        {
            Response.StatusCode = 404;
            Response.ContentType = "text/html; charset=utf-8";
            await Response.WriteAsync("<html><body style=\"font-family:sans-serif;background:#101010;color:#ddd;padding:2em\"><h3>Weboberfläche nicht verfügbar</h3><p>Das Werkzeug läuft nicht mehr oder die Adresse ist abgelaufen.</p></body></html>").ConfigureAwait(false);
            return;
        }

        var prefix = Request.PathBase.Value + "/FlimmerTools/Web/" + run.Id + "/" + run.WebSecret;
        var raw = Request.Path.Value ?? string.Empty;
        if (string.IsNullOrEmpty(path) && !raw.EndsWith('/'))
        {
            Response.Redirect(prefix + "/" + Request.QueryString.Value);
            return;
        }

        await _proxy.ForwardAsync(HttpContext, run.WebPort.Value, prefix, RawRest(run) ?? path ?? string.Empty).ConfigureAwait(false);
    }

    // The path after the prefix exactly as the browser sent it (still URL-encoded), without the query.
    private string? RawRest(Run run)
    {
        var raw = HttpContext.Features.Get<IHttpRequestFeature>()?.RawTarget;
        var marker = "/" + run.Id + "/" + run.WebSecret + "/";
        var i = raw?.IndexOf(marker, StringComparison.Ordinal) ?? -1;
        if (raw == null || i < 0)
        {
            return null;
        }

        var rest = raw[(i + marker.Length)..];
        var q = rest.IndexOf('?', StringComparison.Ordinal);
        return q >= 0 ? rest[..q] : rest;
    }

    private static object Dto(Run r) => new
    {
        id = r.Id,
        tool = r.ToolId,
        toolName = r.ToolName,
        input = r.Input,
        target = r.TargetName,
        targetPath = r.TargetPath,
        started = r.Started,
        ended = r.Ended,
        exitCode = r.ExitCode,
        state = r.State,
        mode = r.Mode,
        error = r.Error,
        webPort = r.WebPort,
        end = r.End
    };
}
