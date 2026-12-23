using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Yug;

public record Reply(string Answer,string Proposal);

public static class Assistant
{
    public const string Model = "gpt-4.1-mini";
    private const string Instructions = """
        You are Yug, a Windows 11 assistant. Give a helpful concise plain text answer. Ask a clarifying question if ambiguous.
        You have no access to this PC. You cannot run commands or claim completion. Only on an explicit request for an action,
        you may suggest one supported local request in proposal for separate user review. Otherwise proposal must be an empty string.
        Supported: Open Calculator, Open Notepad, Open Settings, Open Paint, Open Task Manager, Open Bluetooth, Open Downloads,
        Open Documents, Open Desktop, Open Pictures, Open https://example.org, Search the web for QUERY, Find file NAME,
        Create folder NAME (in Documents), Take a note TEXT (in Documents/Yug Notes), Check PC status.
        Never propose shell commands, submit data, invent personal details or include secrets in an address.
        """;
    public static Plan Review(string prompt)
    {
        string question=Planner.Clean(prompt);
        return new(Job.Ask,question,$"OpenAI  •  {Model}  •  API charges may apply\nThe app sends this text and fixed instructions. It attaches no files, previous requests or PC results.\n\n{question}");
    }
    public static async Task<Reply> Ask(HttpClient http,string key,string question,CancellationToken token)
    {
        using var request=new HttpRequestMessage(HttpMethod.Post,"https://api.openai.com/v1/responses");
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
        request.Content=JsonContent.Create(new {
            model=Model, input=question, instructions=Instructions, store=false, max_output_tokens=1800,
            text=new { format=new { type="json_schema", name="yug_response", strict=true,
               schema=new { type="object",properties=new {answer=new {type="string"},proposal=new {type="string"}},
                   required=new[]{"answer","proposal"},additionalProperties=false } } }
        });
        using var response=await http.SendAsync(request,token);
        if(!response.IsSuccessStatusCode) throw new InvalidOperationException((int)response.StatusCode switch {
            401=>"OpenAI rejected the key. Replace it in API key settings.",
            429=>"OpenAI rate or spending limit reached. Check your API billing or try later.",
            403 or 404=>"Your key may not have access to the model "+Model+".",
            _=>"OpenAI returned HTTP "+(int)response.StatusCode+". No action was taken on your PC."
        });
        using var json=JsonDocument.Parse(await response.Content.ReadAsStreamAsync(token));
        if(json.RootElement.GetProperty("status").GetString()=="completed")
        foreach(var part in json.RootElement.GetProperty("output").EnumerateArray())
        {
            if (part.GetProperty("type").GetString()!="message") continue;
            foreach(var item in part.GetProperty("content").EnumerateArray())
            {
                if (item.GetProperty("type").GetString()=="refusal") return new("OpenAI declined the request.","");
                if (item.GetProperty("type").GetString()!="output_text") continue;
                using var body=JsonDocument.Parse(item.GetProperty("text").GetString()!);
                return new(body.RootElement.GetProperty("answer").GetString()??"",body.RootElement.GetProperty("proposal").GetString()??"");
            }
        }
        throw new InvalidOperationException("The response was incomplete. Try a shorter question.");
    }
}
