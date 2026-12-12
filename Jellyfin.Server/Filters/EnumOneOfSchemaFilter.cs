using System;
using System.Collections.Generic;
using Jellyfin.Data.Attributes;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Jellyfin.Server.Filters;

/// <summary>
/// Replaces <c>enum</c> objects with a <c>oneOf</c> array of <c>const</c> values in OpenAPI 3.1 documents so <see cref="ObsoleteAttribute"/> members can be marked as deprecated.
/// </summary>
public class EnumOneOfSchemaFilter : ISchemaFilter
{
    /// <inheritdoc />
    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
    {
        var type = context.Type.IsEnum ? context.Type : Nullable.GetUnderlyingType(context.Type);
        if (type is null || !type.IsEnum)
        {
            return;
        }

        if (schema is not OpenApiSchema { Enum.Count: > 0 } concreteSchema)
        {
            return;
        }

        var oneOf = new List<IOpenApiSchema>();
        foreach (var enumName in Enum.GetNames(type))
        {
            var member = type.GetMember(enumName)[0];
            if (member.IsDefined(typeof(OpenApiIgnoreEnumAttribute), false))
            {
                continue;
            }

            oneOf.Add(new OpenApiSchema
            {
                Const = enumName,
                Deprecated = member.IsDefined(typeof(ObsoleteAttribute), false)
            });
        }

        // TODO removing the type cleans up the SwaggerUI schema view but Redoc will no longer display the const values as strings
        // concreteSchema.Type = null;

        concreteSchema.Enum = null;
        concreteSchema.OneOf = oneOf;
    }
}
