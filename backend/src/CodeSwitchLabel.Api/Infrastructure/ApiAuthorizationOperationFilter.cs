using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace CodeSwitchLabel.Api.Infrastructure;

public sealed class ApiAuthorizationOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var metadata = context.ApiDescription.ActionDescriptor.EndpointMetadata;
        var authorization = metadata.OfType<IAuthorizeData>().ToArray();

        if (authorization.Length == 0 || metadata.OfType<IAllowAnonymous>().Any())
        {
            operation.Security = [];
            return;
        }

        var roleRequirements = authorization
            .Select(data => data.Roles?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [])
            .Where(roles => roles.Length > 0)
            .Select(roles => $"**{string.Join("** hoặc **", roles)}**")
            .Distinct();
        var roles = string.Join("; đồng thời phải thuộc ", roleRequirements);
        var access = roles.Length == 0 ? "Yêu cầu đăng nhập bằng JWT." : $"Vai trò yêu cầu: {roles}.";
        operation.Description = string.IsNullOrWhiteSpace(operation.Description)
            ? access
            : $"{operation.Description}\n\n{access}";
    }
}
