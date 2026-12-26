using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ZStack.AspNetCore.UnifyResult.Tests;

public sealed record Order(int Id);

[ApiController, Route("orders"), UnifyResult]
public sealed class OrdersController : ControllerBase
{
    public const string Sentinel = "must-not-reach-the-client";

    [HttpGet("{id:int}", Name = "OrderById")]
    public ActionResult<Order> Get(int id) => new Order(id);

    [HttpGet("created")]
    [ProducesResponseType<Order>(201)]
    public IActionResult CreatedOrder() => CreatedAtAction(nameof(Get), new { id = 7 }, new Order(7));

    [HttpGet("accepted")]
    public IActionResult AcceptedOrder() => Accepted("/orders/7", new Order(7));

    [HttpGet("page")]
    public IActionResult Page(int page)
    {
        HttpContext.SetUnifyResultExtras(new { page, total = 18 });
        return new JsonResult(new[] { new Order(page) });
    }

    [HttpGet("empty")]
    [ProducesResponseType(204)]
    public IActionResult EmptyResult() => NoContent();

    [HttpGet("file")]
    public IActionResult Download() => File("data"u8.ToArray(), "application/octet-stream", "orders.bin");

    [HttpGet("redirect")]
    public IActionResult RedirectOrder() => Redirect("/orders/7");

    [HttpGet("text")]
    [Produces("text/plain")]
    public IActionResult Text() => Content("raw", "text/plain");

    [HttpGet("string")]
    public string RawString() => "raw";

    [HttpGet("stream")]
    public async IAsyncEnumerable<Order> StreamOrders()
    {
        yield return new Order(7);
        await Task.Yield();
        yield return new Order(8);
    }

    [HttpGet("shared/{format}")]
    public IActionResult Shared([FromServices] SharedResults results, string format, int page)
    {
        HttpContext.SetUnifyResultExtras(page);
        return format == "json" ? results.Json : results.Object;
    }

    [HttpGet("wrapped")]
    public RESTfulResult<Order> Wrapped() => new() { Code = 27, Success = true, Result = new Order(7) };

    [HttpGet("bad")]
    public IActionResult Bad()
    {
        HttpContext.SetUnifyResultExtras(Sentinel);
        return BadRequest(new { secret = Sentinel });
    }

    [HttpGet("bad-model")]
    public IActionResult BadModel()
    {
        ModelState.AddModelError("token", Sentinel);
        return BadRequest(ModelState);
    }

    [HttpGet("validate")]
    [ProducesResponseType<Order>(200)]
    [ProducesResponseType<ProblemDetails>(400, "application/problem+json")]
    public ActionResult<Order> Validate([Range(1, 10, ErrorMessage = Sentinel)] int id) => new Order(id);

    [HttpGet("missing")]
    [ProducesResponseType<ProblemDetails>(404, "application/problem+json")]
    public IActionResult Missing() => NotFound();

    [HttpGet("throw")]
    public Order Fail()
    {
        HttpContext.SetUnifyResultExtras(Sentinel);
        throw new InvalidOperationException(Sentinel);
    }

    [HttpGet("raw"), NonUnify]
    public Order Raw() => new(7);

    [HttpGet("native-error"), NonUnify]
    public Order NativeError() => throw new InvalidOperationException(Sentinel);

    [HttpGet("named"), UnifyResult("short")]
    public ActionResult<Order> Named() => new Order(7);
}

public sealed class SharedResults
{
    public JsonResult Json { get; } = new(new Order(7));
    public ObjectResult Object { get; } = new(new Order(7)) { DeclaredType = typeof(Order) };
}

[ApiController, Route("native")]
public sealed class NativeController : ControllerBase
{
    [HttpGet]
    public Order Get() => new(7);

    [HttpGet("marked"), UnifyResult]
    public Order Marked() => new(7);
}

[ApiController, Route("excluded"), NonUnify]
public sealed class ExcludedController : ControllerBase
{
    [HttpGet, UnifyResult]
    public Order Get() => new(7);
}
