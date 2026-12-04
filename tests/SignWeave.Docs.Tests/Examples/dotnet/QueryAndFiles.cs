// docs:begin files-usings
using Notebook.Client;
using Notebook.Client.Contracts;
using Notebook.Client.Rest;
// docs:end files-usings

namespace DocsExamples;

public static class QueryAndFiles
{
    // docs:begin query
    public static async Task<IReadOnlyList<Note>> YellowNotesAsync(INotebookClient client, string text)
    {
        // GET notes?Text=…&Color=Yellow&Tags=home&Tags=urgent&Page=1&PageSize=50
        var filter = new NoteFilter(Text: text, Color: NoteColor.Yellow, Tags: ["home", "urgent"], PageSize: 50);

        return await client.Rest.Notes.ListAsync(filter) is NotesListResult.Ok ok
            ? ok.Value.Items
            : throw new InvalidOperationException("The notes could not be listed.");
    }
    // docs:end query

    // docs:begin upload
    public static async Task<Attachment> AttachAsync(INotebookClient client, string path, string caption)
    {
        await using var content = File.OpenRead(path);          // the caller owns the stream
        var form = new AttachmentsUploadForm(new FileUpload(content, Path.GetFileName(path), "text/plain"), Caption: caption);

        return await client.Rest.Attachments.UploadAsync(form) is AttachmentsUploadResult.Ok ok    // sent as multipart/form-data
            ? ok.Value
            : throw new InvalidOperationException("The upload was refused.");    // 400: the body names the fields
    }
    // docs:end upload

    // docs:begin download
    public static async Task<string> SaveExportAsync(INotebookClient client, string folder)
    {
        await using var file = await client.Rest.Attachments.ExportAsync().EnsureSuccess();   // a FileResponse owns the response: dispose it
        var path = Path.Combine(folder, Path.GetFileName(file.FileName ?? "export.csv"));

        await using var target = File.Create(path);
        await file.Content.CopyToAsync(target);                  // the body, as a stream
        return path;
    }
    // docs:end download

    // docs:begin download-arm
    public static async Task<bool> DownloadToAsync(INotebookClient client, int id, Stream target)
    {
        if (await client.Rest.Attachments.DownloadAsync(id) is not AttachmentsDownloadResult.Ok found)
            return false;                                        // 404: no such attachment

        await using var file = found.Value;                      // FileResponse
        await file.Content.CopyToAsync(target);
        return true;
    }
    // docs:end download-arm
}
