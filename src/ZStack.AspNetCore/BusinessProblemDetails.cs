using Microsoft.AspNetCore.Mvc;

namespace ZStack.AspNetCore;

/// <summary>
/// 标识已筛选的业务错误。4xx 响应的 <see cref="ProblemDetails.Detail"/> 仅可包含明确授权公开的提示。
/// 业务码置于 <see cref="ProblemDetails.Extensions"/> 的 code 字段，独立于 HTTP 状态。
/// </summary>
public sealed class BusinessProblemDetails : ProblemDetails;
