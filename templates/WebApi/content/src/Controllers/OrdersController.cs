using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
#if (DirectoryConfiguration)
using Microsoft.Extensions.Options;
#endif

namespace ZStackWebApi.Controllers;

[ApiController]
[Route("api/orders")]
#if (DirectoryConfiguration)
public sealed class OrdersController(IOptions<OrderOptions> options) : ControllerBase
#else
public sealed class OrdersController : ControllerBase
#endif
{
    [HttpGet("{id:int}")]
#if (UseOpenApi)
    [EndpointSummary("按编号查询订单")]
    [ProducesResponseType<OrderResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
#endif
    public ActionResult<OrderResponse> Get([Range(1, int.MaxValue)] int id)
    {
        if (id != 1)
        {
            return NotFound();
        }

#if (DirectoryConfiguration)
        return new OrderResponse(id, options.Value.DefaultStatus);
#else
        return new OrderResponse(id, "pending");
#endif
    }
}

public sealed record OrderResponse(int Id, string Status);
