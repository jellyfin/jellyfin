using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Jellyfin.Data.Enums;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.TypedBaseItem
{
    public class BaseItemKindTests
    {
        public static TheoryData<Type> BaseItemKind_TestData()
        {
            var data = new TheoryData<Type>();

            // Not only those that are loaded already, because that depends on which tests were discovered before.
            foreach (var path in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll"))
            {
                var name = Path.GetFileNameWithoutExtension(path);
                if (IsProjectAssemblyName(name))
                {
                    var baseItemTypes = Assembly.Load(name).GetTypes()
                        .Where(targetType => targetType.IsClass
                                             && !targetType.IsAbstract
                                             && targetType.IsSubclassOf(typeof(MediaBrowser.Controller.Entities.BaseItem)));
                    foreach (var baseItemType in baseItemTypes)
                    {
                        data.Add(baseItemType);
                    }
                }
            }

            return data;
        }

        [Theory]
        [MemberData(nameof(BaseItemKind_TestData))]
        public void EnumParse_GivenValidBaseItemType_ReturnsEnumValue(Type baseItemDescendantType)
        {
            var enumValue = Enum.Parse<BaseItemKind>(baseItemDescendantType.Name);
            Assert.True(Enum.IsDefined(enumValue));
        }

        [Theory]
        [MemberData(nameof(BaseItemKind_TestData))]
        public void GetBaseItemKind_WhenCalledAfterDefaultCtor_DoesNotThrow(Type baseItemDescendantType)
        {
            var defaultConstructor = baseItemDescendantType.GetConstructor(Type.EmptyTypes);
            var instance = (MediaBrowser.Controller.Entities.BaseItem)defaultConstructor!.Invoke(null);
            var exception = Record.Exception(() => instance.GetBaseItemKind());
            Assert.Null(exception);
        }

        private static bool IsProjectAssemblyName(string? name)
        {
            if (name is null)
            {
                return false;
            }

            return name.StartsWith("Jellyfin", StringComparison.OrdinalIgnoreCase)
                   || name.StartsWith("Emby", StringComparison.OrdinalIgnoreCase)
                   || name.StartsWith("MediaBrowser", StringComparison.OrdinalIgnoreCase);
        }
    }
}
