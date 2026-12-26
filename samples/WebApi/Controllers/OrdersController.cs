using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;

namespace WebApi.Controllers;

[ApiController]
[Route("api/orders")]
public sealed class OrdersController : ControllerBase
{
    [HttpGet("{id:int}")]
    public IActionResult Get([Range(1, int.MaxValue)] int id) =>
        id == 1 ? Ok(new { id, status = "pending" }) : NotFound();
}
