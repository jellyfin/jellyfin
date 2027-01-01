using System.Collections.Generic;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Jellyfin.Server.Filters;

/// <summary>
/// Replaces <c>allOf</c> reference wrappers with a <c>oneOf</c> union of <c>null</c> and the schema reference.
/// See https://github.com/domaindrivendev/Swashbuckle.AspNetCore/issues/3649 for more context.
/// </summary>
public class NullOneOfSchemaFilter : ISchemaFilter
{
    /// <inheritdoc />
    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
    {
        if (schema is not OpenApiSchema { Type: JsonSchemaType.Null, AllOf.Count: 1, OneOf: null or { Count: 0 } } concreteSchema)
        {
            return;
        }

        concreteSchema.OneOf = new List<IOpenApiSchema>
        {
            concreteSchema.AllOf[0],
            new OpenApiSchema { Type = JsonSchemaType.Null }
        };

        concreteSchema.Type = null;
        concreteSchema.AllOf = null;
    }
}
