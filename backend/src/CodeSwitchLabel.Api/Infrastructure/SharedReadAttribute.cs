using System.Collections.Concurrent;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CodeSwitchLabel.Api.Infrastructure;

/// <summary>
/// Opt in only for materialized GET results independent of the caller and headers.
/// Runs after authorization and model validation. No results survive the action.
/// Each response still goes through its own result filters and content negotiation.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class SharedReadAttribute : Attribute, IAsyncActionFilter
{
    private readonly ConcurrentDictionary<(IHostEnvironment, string, string, string),
        TaskCompletionSource<object?>> pending = new();

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var request = context.HttpContext.Request;
        if (!HttpMethods.IsGet(request.Method) || !context.ModelState.IsValid)
        {
            await next();
            return;
        }

        var key = (context.HttpContext.RequestServices.GetRequiredService<IHostEnvironment>(),
            context.ActionDescriptor.Id, request.Path.ToString(), request.QueryString.ToString());
        var signal = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var current = pending.GetOrAdd(key, signal);
        if (current != signal)
        {
            var value = await current.Task.WaitAsync(context.HttpContext.RequestAborted);
            if (value is not null)
                context.Result = new OkObjectResult(value);
            else
                await next(); // An aborted or failed leader must not fail other callers.
            return;
        }

        object? result = null;
        try
        {
            var action = await next();
            if (action is { Exception: null, Canceled: false, Result: ObjectResult { StatusCode: null or 200 } ok })
                result = ok.Value;
        }
        finally
        {
            pending.TryRemove(key, out _);
            signal.SetResult(result);
        }
    }
}
