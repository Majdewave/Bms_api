using System.Text.Json.Serialization;

namespace Clienta.Api.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum InterpretationContentFormat
{
    PlainText = 0,
    Html = 1,
}
