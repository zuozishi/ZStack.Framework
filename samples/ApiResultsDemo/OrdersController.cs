using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using ZStack.AspNetCore.UnifyResult;
using ZStack.Exceptions;

namespace ApiResultsDemo;

[ApiController]
[Route("api/orders")]
[UnifyResult]
public sealed class OrdersController : ControllerBase
{
    private static readonly Order[] Orders = [new(1, "pending"), new(2, "paid"), new(3, "shipped")];

    [HttpGet]
    [EndpointSummary("分页查询订单")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<Order[]>(StatusCodes.Status200OK)]
    public ActionResult<Order[]> List([Range(1, 100)] int page = 1, [Range(1, 50)] int pageSize = 2)
    {
        HttpContext.SetUnifyResultExtras(new { page, pageSize, total = Orders.Length });
        return Orders.Skip((page - 1) * pageSize).Take(pageSize).ToArray();
    }

    [HttpGet("{id:int}")]
    [EndpointSummary("返回统一格式的订单")]
    [ProducesResponseType<Order>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public ActionResult<Order> Get(int id) => Find(id);

    [HttpGet("raw/{id:int}")]
    [NonUnify]
    [EndpointSummary("返回原始订单或 Problem Details")]
    [ProducesResponseType<Order>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public ActionResult<Order> GetRaw(int id) => Find(id);

    private static Order Find(int id) =>
        Orders.FirstOrDefault(order => order.Id == id)
        ?? throw Oops.Business(10001, "订单不存在", StatusCodes.Status404NotFound);
}

public sealed record Order(int Id, string Status);
