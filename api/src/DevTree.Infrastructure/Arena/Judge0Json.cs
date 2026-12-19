using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace DevTree.Infrastructure.Arena;

// Judge0 (and the proxies / tunnels / gateways in front of it) can ignore a request body that arrives with
// "Transfer-Encoding: chunked", which is what PostAsJsonAsync sends. Judge0 then sees no fields at all and answers
// 422 {"source_code":["can't be blank"],"language_id":["can't be blank", ...]}.
// A fully buffered StringContent carries a Content-Length header, so the body always arrives.
internal static class Judge0Json
{
    public static StringContent Body(object value)
    {
        var content = new StringContent(JsonSerializer.Serialize(value), new UTF8Encoding(false));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return content;
    }
}
