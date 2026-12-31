using System.Xml;
using System.Xml.Schema;
using Wyciag;

if (args.Length != 1)
{
    Console.Error.WriteLine("Run from the repository root with the folder containing 02.xsd, 03.xsd, 04.xsd and 08.xsd.");
    return 2;
}

foreach (string version in new[] { "02", "03", "04", "08" })
{
    string schemaFile = Path.Combine(args[0], version + ".xsd");
    string sample = Path.Combine("tests", "Wyciag.Tests", "Samples", $"camt{version}.xml");
    var settings = new XmlReaderSettings
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = 2_000_000
    };
    using (var stream = File.OpenRead(schemaFile))
    using (var schema = XmlReader.Create(stream, settings))
    {
        settings.Schemas.XmlResolver = null;
        settings.Schemas.Add($"urn:iso:std:iso:20022:tech:xsd:camt.053.001.{version}", schema);
    }
    settings.ValidationType = ValidationType.Schema;
    settings.ValidationFlags = XmlSchemaValidationFlags.ReportValidationWarnings;
    settings.ValidationEventHandler += (_, error) => throw error.Exception;
    using (var stream = File.OpenRead(sample))
    using (var reader = XmlReader.Create(stream, settings))
        while (reader.Read()) { }

    using var input = File.OpenRead(sample);
    if (StatementReader.Camt053(input) is not ReadResult.Success batch)
        throw new InvalidDataException($"Wyciag rejected {sample}.");
    var statement = batch.Statements.Single();
    Console.WriteLine(FormattableString.Invariant(
        $"{version} schema valid, {statement.Entries.Count} entries, net {statement.Net} {statement.Currency}"));
}
return 0;
