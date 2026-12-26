using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
#if (EnableExceptions)
using ZStack.Exceptions;
#endif
#if (EnableUnifyResult)
using ZStack.AspNetCore.UnifyResult;
#endif
#if ((DirectoryConfiguration || EnableYaml || EnableOptions))
using Microsoft.Extensions.Options;
#endif

namespace ZStackWebApi.Controllers;

[ApiController]
#if (EnableUnifyResult)
[UnifyResult]
#endif
[Route("api/orders")]
#if ((DirectoryConfiguration || EnableYaml || EnableOptions))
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
#if (EnableExceptions)
            throw Oops.Business(10001, "Order not found", StatusCodes.Status404NotFound);
#else
            return NotFound();
#endif
        }

#if ((DirectoryConfiguration || EnableYaml || EnableOptions))
        return new OrderResponse(id, options.Value.DefaultStatus);
#else
        return new OrderResponse(id, "pending");
#endif
    }
}

public sealed record OrderResponse(int Id, string Status);
