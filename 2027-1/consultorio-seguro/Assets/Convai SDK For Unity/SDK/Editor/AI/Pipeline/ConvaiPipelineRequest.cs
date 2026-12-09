using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Newtonsoft.Json.Linq;

namespace Convai.Editor.AI.Pipeline
{
    /// <summary>Fills a fresh request, leaving omitted arguments at the request's own defaults.</summary>
    internal static class ConvaiPipelineRequest
    {
        internal static TRequest Create<TRequest>(object arguments) where TRequest : new() =>
            (TRequest)Fill(new TRequest(), arguments);

        private static object Fill(object request, object arguments)
        {
            foreach (PropertyInfo argument in arguments.GetType().GetProperties())
            {
                PropertyInfo property = request.GetType().GetProperty(argument.Name,
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase);
                if (property == null || !property.CanWrite)
                    throw new InvalidOperationException($"{request.GetType().Name} has no writable argument {argument.Name}.");

                object value = argument.GetValue(arguments);
                if (value != null)
                {
                    string name = char.ToLowerInvariant(property.Name[0]) + property.Name.Substring(1);
                    property.SetValue(request, ConvertValue(value, property.PropertyType, name));
                }
            }

            return request;
        }

        private static object ConvertValue(object value, Type target, string name)
        {
            if (value == null) return null;
            target = Nullable.GetUnderlyingType(target) ?? target;
            if (target.IsInstanceOfType(value)) return value;
            if (target == typeof(long) && value is string id)
                return ConvaiMcpEntityRef.ParseId(id, name);
            if (target == typeof(long[]) && value is string[] ids)
                return ConvaiMcpEntityRef.ParseIds(ids, name);
            if (target == typeof(float) && value is double number) return (float)number;
            if (target == typeof(int) && value is long integer) return checked((int)integer);
            if (target == typeof(string) && value is Enum) return value.ToString();
            if (target == typeof(Dictionary<string, string>) && value is JObject json)
                return json.ToObject<Dictionary<string, string>>();

            if (value is Array items && (target.IsArray ||
                target.IsGenericType && target.GetGenericTypeDefinition() == typeof(List<>)))
            {
                Type element = target.IsArray ? target.GetElementType() : target.GetGenericArguments()[0];
                Array converted = Array.CreateInstance(element, items.Length);
                for (int i = 0; i < items.Length; i++)
                    converted.SetValue(ConvertValue(items.GetValue(i), element, name), i);
                return target.IsArray ? converted : Activator.CreateInstance(target, (IEnumerable)converted);
            }

            if (value is Unity.Pipeline.Commands.IStructuredCommandInput && target.IsClass)
                return Fill(Activator.CreateInstance(target), value);

            throw new InvalidOperationException($"Unsupported argument conversion for {name}: {value.GetType().Name} to {target.Name}.");
        }
    }
}
