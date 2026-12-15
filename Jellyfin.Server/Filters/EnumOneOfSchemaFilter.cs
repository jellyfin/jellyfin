using System;
using System.Collections.Generic;
using System.Xml;
using System.Xml.XPath;
using Jellyfin.Data.Attributes;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Jellyfin.Server.Filters;

/// <summary>
/// Replaces <c>enum</c> objects with a <c>oneOf</c> array of <c>const</c> values in OpenAPI 3.1 documents so <see cref="ObsoleteAttribute"/> members can be marked as deprecated.
/// </summary>
public class EnumOneOfSchemaFilter : ISchemaFilter
{
    private readonly Dictionary<string, string> _summaries = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="EnumOneOfSchemaFilter"/> class.
    /// </summary>
    /// <param name="xmlFiles">The XML documentation files used for enum value descriptions.</param>
    public EnumOneOfSchemaFilter(IEnumerable<string> xmlFiles)
    {
        foreach (var xmlFile in xmlFiles)
        {
            using var reader = XmlReader.Create(xmlFile);
            var members = new XPathDocument(reader).CreateNavigator().Select("/doc/members/member[starts-with(@name, 'F:')]");

            foreach (XPathNavigator member in members)
            {
                var summary = member.SelectSingleNode("summary")?.InnerXml;

                if (!string.IsNullOrWhiteSpace(summary))
                {
                    _summaries[member.GetAttribute("name", string.Empty)] = XmlCommentsTextHelper.Humanize(summary);
                }
            }
        }
    }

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
                Description = _summaries.GetValueOrDefault(XmlCommentsNodeNameHelper.GetMemberNameForFieldOrProperty(member)),
                Deprecated = member.IsDefined(typeof(ObsoleteAttribute), false)
            });
        }

        concreteSchema.Enum = null;
        concreteSchema.OneOf = oneOf;
    }
}
