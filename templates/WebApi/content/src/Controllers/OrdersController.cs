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
    public IActionResult Get([Range(1, int.MaxValue)] int id)
    {
        if (id != 1)
        {
            return NotFound();
        }

#if (DirectoryConfiguration)
        return Ok(new { id, status = options.Value.DefaultStatus });
#else
        return Ok(new { id, status = "pending" });
#endif
    }
}
