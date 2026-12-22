using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi;

namespace ClinicApi.Platform;

/// <summary>Declares bearer auth and the idempotency header in the generated OpenAPI contract.</summary>
public static class OpenApiContract
{
    public static IServiceCollection AddClinicOpenApi(this IServiceCollection services)
    {
        services.AddOpenApi(options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Components ??= new OpenApiComponents();
                document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
                document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    BearerFormat = "JWT",
                    Description = "Patient or staff token from POST /v1/auth/token.",
                };
                return Task.CompletedTask;
            });

            options.AddOperationTransformer((operation, context, _) =>
            {
                if (context.Description.ActionDescriptor.EndpointMetadata.OfType<IAuthorizeData>().Any())
                {
                    operation.Security ??= new List<OpenApiSecurityRequirement>();
                    operation.Security.Add(new OpenApiSecurityRequirement
                    {
                        [new OpenApiSecuritySchemeReference("Bearer", context.Document)] = new List<string>(),
                    });
                }

                var relativePath = context.Description.RelativePath ?? "";
                if (string.Equals(context.Description.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase) &&
                    relativePath.TrimEnd('/').EndsWith("v1/bookings", StringComparison.OrdinalIgnoreCase))
                {
                    operation.Parameters ??= new List<IOpenApiParameter>();
                    operation.Parameters.Add(new OpenApiParameter
                    {
                        Name = "Idempotency-Key",
                        In = ParameterLocation.Header,
                        Required = true,
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String },
                    });
                }

                if (string.Equals(context.Description.HttpMethod, "PATCH", StringComparison.OrdinalIgnoreCase) &&
                    relativePath.Contains("v1/bookings/{id", StringComparison.OrdinalIgnoreCase))
                {
                    operation.Parameters ??= new List<IOpenApiParameter>();
                    operation.Parameters.Add(new OpenApiParameter
                    {
                        Name = "If-Match",
                        In = ParameterLocation.Header,
                        Required = true,
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String },
                    });
                }

                return Task.CompletedTask;
            });
        });

        return services;
    }
}
