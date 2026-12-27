using System.IO.Compression;
using System.Net;
using System.Text;
using System.Xml;
using HospitalManagementSystem.Data;
using HospitalManagementSystem.Models;

namespace HospitalManagementSystem.Web;

public sealed partial class HospitalWebServer
{
    private static async Task Download(HttpListenerResponse res, string filename, string type, byte[] data)
    {
        res.Headers["Cache-Control"] = "no-store";
        res.Headers["Content-Disposition"] = $"attachment; filename=\"{filename}\"";
        res.Headers["X-Content-Type-Options"] = "nosniff";
        res.ContentType = type;
        res.ContentLength64 = data.Length;
        await res.OutputStream.WriteAsync(data);
        res.Close();
    }

    private static async Task Files(HttpListenerRequest req, HttpListenerResponse res, HospitalRepository repo, UserSessionInfo user)
    {
        if (req.HttpMethod == "GET" && req.QueryString["export"] is string key)
        {
            var records = repo.Records(key, user);
            repo.Audit(user, "Export", key);
            await Download(res, key + ".xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", Workbook(records));
            return;
        }
        if (!TryParseId(req.QueryString["id"] ?? "", out int id)) throw new ValidationException("Missing identifier.");
        if (req.HttpMethod == "POST")
        {
            if (HospitalRepository.Role(user.Role) != HospitalRepository.Admin) throw new UnauthorizedAccessException();
            if (req.ContentLength64 is <= 0 or > 2097152) throw new ValidationException("Select a PDF of at most 2 MiB.");
            byte[] bytes = new byte[req.ContentLength64];
            await req.InputStream.ReadExactlyAsync(bytes);
            repo.Attach(user, id, bytes);
            await WriteJsonAsync(res, HttpStatusCode.Created, new { success = true });
        }
        else if (req.HttpMethod == "GET" && req.QueryString["list"] == "1")
            await WriteJsonAsync(res, HttpStatusCode.OK, repo.Attachments(user, id));
        else if (req.HttpMethod == "GET")
            await Download(res, $"referral-{id}.pdf", "application/pdf", repo.Download(user, id));
        else throw new UnauthorizedAccessException();
    }

    // Inline strings keep user input literal, including values beginning with formula characters.
    private static byte[] Workbook(List<Entry> records)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            void Part(string name, string text)
            {
                using var output = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                output.Write(text);
            }
            Part("[Content_Types].xml", """
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                </Types>
                """);
            Part("_rels/.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>
                """);
            Part("xl/workbook.xml", """
                <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="Records" sheetId="1" r:id="rId1"/></sheets></workbook>
                """);
            Part("xl/_rels/workbook.xml.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/></Relationships>
                """);
            using var stream = zip.CreateEntry("xl/worksheets/sheet1.xml").Open();
            using var xml = XmlWriter.Create(stream);
            xml.WriteStartElement("worksheet", "http://schemas.openxmlformats.org/spreadsheetml/2006/main");
            xml.WriteStartElement("sheetData");
            void Row(IEnumerable<string> values)
            {
                xml.WriteStartElement("row");
                foreach (var value in values)
                {
                    xml.WriteStartElement("c");
                    xml.WriteAttributeString("t", "inlineStr");
                    xml.WriteStartElement("is");
                    xml.WriteElementString("t", new string(value.Where(XmlConvert.IsXmlChar).ToArray()));
                    xml.WriteEndElement();
                    xml.WriteEndElement();
                }
                xml.WriteEndElement();
            }
            var keys = records.SelectMany(r => r.Fields.Keys).Distinct().ToArray();
            Row(["Record", "Patient identity", "Status", "Payment", "Author", "Created", .. keys]);
            foreach (var r in records) Row([r.Id.ToString(), r.Name, r.Status, r.Payment, r.Author, r.Created, .. keys.Select(r.Get)]);
            xml.WriteEndElement();
            xml.WriteEndElement();
        }
        return buffer.ToArray();
    }
}
