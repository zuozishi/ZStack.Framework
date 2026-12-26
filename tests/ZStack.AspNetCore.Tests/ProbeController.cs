using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;

namespace ZStack.AspNetCore.Tests;

internal sealed class OrderConflictException : Exception;

[ApiController]
[Route("api")]
public sealed class ProbeController : ControllerBase
{
    internal const string Sentinel = "synthetic-private-value";

    [HttpGet("ok")]
    public IActionResult Normal() => Ok(new { id = 1 });

    [HttpGet("created")]
    public IActionResult Create() => Created("/orders/7", new { id = 7 });

    [HttpGet("accepted")]
    public IActionResult Queue() => Accepted("/orders/7", new { id = 7 });

    [HttpGet("empty")]
    public IActionResult WithoutContent() => NoContent();

    [HttpGet("bad")]
    public IActionResult Reject() => BadRequest(new { code = "order_rejected" });

    [HttpGet("missing")]
    public IActionResult Missing() => NotFound(new { code = "order_missing" });

    [HttpGet("redirect")]
    public IActionResult RedirectOrder() => Redirect("/orders/7");

    [HttpGet("file")]
    public IActionResult Download() => File("data"u8.ToArray(), "application/octet-stream", "orders.bin");

    [HttpGet("validate")]
    public IActionResult Validate([FromQuery, Required(ErrorMessage = Sentinel)] string name) => Ok(name);

    [HttpGet("error")]
    public IActionResult Fail() => throw new InvalidOperationException(Sentinel);

    [HttpGet("conflict")]
    public IActionResult ConflictOrder() => throw new OrderConflictException();
}
