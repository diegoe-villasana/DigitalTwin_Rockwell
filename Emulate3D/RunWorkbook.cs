using System.IO.Compression;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Demo3D.Components;

internal static class RunWorkbook
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace T = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly XNamespace D = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private const int RowsPerSheet = 1_048_575;
    private const int OverviewPoints = 12000;
    private sealed record EventRow(long Id, string Type, string Target, string State, string Utc,
        double Elapsed, double Simulation, double PlannedEnd, double Amount, string Units, int Users, int Seed);

    private static readonly (string Title, string Unit, string[] Series)[] ChartGroups =
    [
        ("Usuarios simultáneos", "Usuarios", ["Demo_Active_Users","Active_Users","Concurrent_Users"]),
        ("Potencia eléctrica", "kW", ["Power_IT_Served_kW", "Total_Facility_Power_kW", "Total_IT_kW", "Random_IT_Load_Request_kW"]),
        ("Temperatura de sala y racks", "°C", ["Room_Temperature_C", "R1_Inlet_C", "R2_Inlet_C", "R3_Inlet_C", "R4_Inlet_C",
            "Room_Cold_Aisle_C", "Room_Return_C"]),
        ("Humedad relativa", "% HR", ["Room_Humidity_pctRH", "Weather_Humidity_pct", "RACK1_Inlet_RH_pct"]),
        ("Velocidad HVAC", "%", ["External_HVAC1_Speed_pct","External_HVAC2_Speed_pct","HVAC1_PWM_pct",
            "HVAC1_VFD_Speed_Read","HVAC2_VFD_Speed_Read"]),
        ("Eficiencia energética acumulada", "PUE", ["PUE"]),
        ("Aumento de usuarios simulados", "Usuarios adicionales", ["Extra_Simulated_Users"]),
        ("Falla aleatoria de servidor", "Activo (0/1)", ["Random_Server_Failed"]),
        ("Puerta de sala abierta por evento", "Activo (0/1)", ["Random_Door_Open"]),
        ("Falla aleatoria de ambos HVAC", "Activo (0/1)", ["Random_Both_HVAC_Failed"]),
        ("Aumento de temperatura exterior", "°C adicionales", ["Random_Outdoor_Heat_Increase_C"])
    ];

    public static void Create(string log, string destination)
    {
        var heading = new List<string> { "Fecha_hora_local", "Fecha_hora_UTC", "Transcurrido_s",
            "Tiempo_simulado_s", "Modo", "Datos_termicos_validos" };
        int count = 0;
        string started = "", stopped = "", mode = "";
        var chartable = new HashSet<string>();
        var events = new List<EventRow>();
        foreach (string line in File.ReadLines(log))
        {
            using var doc = JsonDocument.Parse(line);
            var record = doc.RootElement;
            switch (record.GetProperty("kind").GetString())
            {
                case "Play": started = record.GetProperty("local").GetString()!; break;
                case "Stop": stopped = record.GetProperty("local").GetString()!; break;
                case "Scenario":
                    var scenario = record.GetProperty("payload");
                    events.Add(new EventRow(scenario.GetProperty("id").GetInt64(), scenario.GetProperty("type").GetString()!,
                        scenario.GetProperty("target").GetString()!, scenario.GetProperty("state").GetString()!,
                        record.GetProperty("utc").GetString()!, record.GetProperty("elapsedSeconds").GetDouble(),
                        scenario.GetProperty("simulationSeconds").GetDouble(), scenario.GetProperty("plannedEndSeconds").GetDouble(),
                        scenario.GetProperty("amount").GetDouble(), scenario.GetProperty("units").GetString()!,
                        scenario.GetProperty("users").GetInt32(), scenario.GetProperty("seed").GetInt32()));
                    break;
                case "Muestra":
                    var payload = record.GetProperty("payload");
                    var values = payload.GetProperty("values");
                    if (count == 0)
                    {
                        mode = payload.GetProperty("mode").GetString()!;
                        heading.AddRange(values.EnumerateObject().Select(field => field.Name));
                    }
                    foreach (var group in ChartGroups)
                        foreach (string series in group.Series)
                            if (!chartable.Contains(series) && values.TryGetProperty(series, out var value) &&
                                value.ValueKind == JsonValueKind.Number &&
                                (!(series.StartsWith("Random_",StringComparison.Ordinal)||series=="Extra_Simulated_Users") ||
                                    value.GetDouble()!=0)) chartable.Add(series);
                    count++;
                    break;
            }
        }

        string temp = destination + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write))
            using (var book = new ZipArchive(file, ZipArchiveMode.Create))
                CreatePackage(book, log, heading, count, started, stopped, mode, chartable, events);
            File.Move(temp, destination, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static void CreatePackage(ZipArchive book, string log, List<string> heading, int count,
        string started, string stopped, string mode, HashSet<string> chartable, List<EventRow> events)
    {
        int sheets = Math.Max(1, (count + RowsPerSheet - 1) / RowsPerSheet);
        var mime = new XElement(T + "Types",
            new XElement(T + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(T + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            Part("/xl/workbook.xml", "sheet.main"),
            Part("/xl/styles.xml", "styles"),
            Part("/xl/worksheets/sheet1.xml", "worksheet"));
        Add(book, "_rels/.rels", Relations(("rId1", "officeDocument", "xl/workbook.xml")));
        var workbookSheets = new XElement(S + "sheets", Sheet("Resumen", 1));
        var workbookLinks = new List<(string, string, string)>
        {
            ("rId1", "worksheet", "worksheets/sheet1.xml"), ("rIdStyles", "styles", "styles.xml")
        };
        bool tables = count > 0;
        using (var samples = File.ReadLines(log).Where(line => line.StartsWith("{\"kind\":\"Muestra\"", StringComparison.Ordinal)).GetEnumerator())
        {
            for (int sheet = 1; sheet <= sheets; sheet++)
            {
                string name = sheet == 1 ? "Datos" : $"Datos_{sheet}";
                int sheetId = sheet + 1;
                int rows = Math.Min(RowsPerSheet, Math.Max(0, count - (sheet - 1) * RowsPerSheet));
                workbookSheets.Add(Sheet(name, sheetId));
                workbookLinks.Add(($"rId{sheetId}", "worksheet", $"worksheets/sheet{sheetId}.xml"));
                mime.Add(Part($"/xl/worksheets/sheet{sheetId}.xml", "worksheet"));
                WriteDataSheet(book, sheetId, heading, rows, samples);
                if (tables)
                {
                    mime.Add(Part($"/xl/tables/table{sheet}.xml", "table"));
                    Add(book, $"xl/worksheets/_rels/sheet{sheetId}.xml.rels", Relations(("rId1", "table", $"../tables/table{sheet}.xml")));
                    Add(book, $"xl/tables/table{sheet}.xml", Table(sheet, heading, rows));
                }
            }
        }
        int nextSheet = sheets + 2;
        for (int i = 0; i < Math.Max(1, (events.Count + RowsPerSheet - 1) / RowsPerSheet); i++)
        {
            int id = AddSheet(i == 0 ? "Eventos" : $"Eventos_{i+1}");
            WriteEventSheet(book, id, events.Skip(i * RowsPerSheet).Take(RowsPerSheet));
        }
        string chartSheet = "Datos";
        int chartRows = count;
        if (count > OverviewPoints && chartable.Count > 0)
        {
            chartSheet = "Tendencias";
            chartRows = WriteOverview(book, AddSheet(chartSheet), log, heading, count, chartable);
        }

        int AddSheet(string name)
        {
            int id = nextSheet++;
            workbookSheets.Add(Sheet(name, id));
            workbookLinks.Add(($"rId{id}", "worksheet", $"worksheets/sheet{id}.xml"));
            mime.Add(Part($"/xl/worksheets/sheet{id}.xml", "worksheet"));
            return id;
        }
        Add(book, "xl/workbook.xml", new XElement(S + "workbook", new XAttribute(XNamespace.Xmlns + "r", R),
            new XElement(S + "bookViews", new XElement(S + "workbookView", new XAttribute("activeTab",0))),
            workbookSheets));
        Add(book, "xl/_rels/workbook.xml.rels", Relations(workbookLinks.ToArray()));
        Add(book, "xl/styles.xml", Styles());

        var charts = ChartGroups.Select(group => (group.Title, group.Unit, Fields: group.Series.Where(chartable.Contains).ToArray()))
            .Where(group => group.Fields.Length > 0).ToArray();
        var summary = new XElement(S + "worksheet", new XAttribute(XNamespace.Xmlns + "r", R),
            new XElement(S + "cols", ColumnWidth(1, 1, 25), ColumnWidth(2, 11, 18)),
            new XElement(S + "sheetData",
                SheetRow(1, [Text("A1","Project Olympus · Historial de simulación",1)], 24),
                SheetRow(3, [Text("A3","Inicio local",1),Text("B3",started)]),
                SheetRow(4, [Text("A4","Fin local",1),Text("B4",stopped)]),
                SheetRow(5, [Text("A5","Modo",1),Text("B5",mode)]),
                SheetRow(6, [Text("A6","Muestras",1),new XElement(S+"c", new XAttribute("r","B6"), new XElement(S+"v",count))]),
                SheetRow(7, [Text("A7","Fuente",1),Text("B7","Mediciones de Emulate3D registradas durante esta corrida")]),
                SheetRow(8, [Text("A8","Hoja Datos",1),Text("B8",count == 0 ? "La corrida terminó antes de recibir muestras." :
                    "Los espacios vacíos indican lecturas no disponibles. Fechas UTC y tiempo desde Play incluidos.")]),
                SheetRow(9, [Text("A9","Gráficas",1),Text("B9",chartSheet == "Tendencias" ?
                    "Toda la corrida en vista resumida. Eventos graficados por máximo del intervalo. Ver Eventos para tiempos exactos." :
                    "Eje horizontal en segundos desde Play. Ver Eventos para tiempos exactos.")]),
                SheetRow(10, [Text("A10","Eventos iniciados",1),Number("B10",events.Count(e=>e.State=="Started"))])
            ), new XElement(S+"mergeCells", new XAttribute("count",1),
                new XElement(S+"mergeCell",new XAttribute("ref","A1:L1"))));
        if (charts.Length > 0 && count > 0)
        {
            summary.Add(new XElement(S + "drawing", new XAttribute(R + "id", "rId1")));
            Add(book, "xl/worksheets/_rels/sheet1.xml.rels", Relations(("rId1", "drawing", "../drawings/drawing1.xml")));
            var drawing = new XElement(D + "wsDr", new XAttribute(XNamespace.Xmlns + "c", C),
                new XAttribute(XNamespace.Xmlns + "r", R), new XAttribute(XNamespace.Xmlns + "a", A));
            var drawingLinks = new List<(string, string, string)>();
            for (int i = 0; i < charts.Length; i++)
            {
                int id = i + 1;
                var (title, unit, fields) = charts[i];
                drawing.Add(ChartAnchor(i, title));
                drawingLinks.Add(($"rId{id}", "chart", $"../charts/chart{id}.xml"));
                Add(book, $"xl/charts/chart{id}.xml", Chart(title, unit, fields, heading, chartSheet, chartRows + 1));
                mime.Add(new XElement(T + "Override", new XAttribute("PartName", $"/xl/charts/chart{id}.xml"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.drawingml.chart+xml")));
            }
            Add(book, "xl/drawings/drawing1.xml", drawing);
            Add(book, "xl/drawings/_rels/drawing1.xml.rels", Relations(drawingLinks.ToArray()));
            mime.Add(new XElement(T + "Override", new XAttribute("PartName", "/xl/drawings/drawing1.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.drawing+xml")));
        }
        Add(book, "xl/worksheets/sheet1.xml", summary);
        Add(book, "[Content_Types].xml", mime);
    }

    private static void WriteDataSheet(ZipArchive book, int id, IReadOnlyList<string> heading, int rows, IEnumerator<string> samples)
    {
        using var stream = book.CreateEntry($"xl/worksheets/sheet{id}.xml", CompressionLevel.Fastest).Open();
        using var xml = XmlWriter.Create(stream);
        xml.WriteStartElement("worksheet", S.NamespaceName);
        xml.WriteAttributeString("xmlns", "r", null, R.NamespaceName);
        new XElement(S + "sheetViews", new XElement(S + "sheetView", new XAttribute("workbookViewId",0),
            new XElement(S + "pane", new XAttribute("xSplit", 3), new XAttribute("ySplit",1),
                new XAttribute("topLeftCell","D2"),new XAttribute("activePane","bottomRight"),new XAttribute("state","frozen")))).WriteTo(xml);
        new XElement(S + "cols",ColumnWidth(1,2,35),ColumnWidth(3,5,20),ColumnWidth(6,heading.Count,21)).WriteTo(xml);
        xml.WriteStartElement("sheetData", S.NamespaceName);
        SheetRow(1, heading.Select((label, index) => Text(Column(index + 1) + "1",label,1)), 34).WriteTo(xml);
        for (int row = 2; row <= rows + 1; row++)
        {
            if (!samples.MoveNext()) throw new InvalidDataException("Registro incompleto al exportar");
            using var doc = JsonDocument.Parse(samples.Current);
            var record = doc.RootElement;
            var payload = record.GetProperty("payload");
            var values = payload.GetProperty("values");
            var cells = new List<XElement?>
            {
                Cell("A"+row,record.GetProperty("local")), Cell("B"+row,record.GetProperty("utc")),
                Cell("C"+row,record.GetProperty("elapsedSeconds")), Cell("D"+row,payload.GetProperty("simulationSeconds")),
                Cell("E"+row,payload.GetProperty("mode")), Cell("F"+row,payload.GetProperty("thermalValid"))
            };
            for (int i = 6; i < heading.Count; i++)
                if (values.TryGetProperty(heading[i], out var value)) cells.Add(Cell(Column(i+1)+row, value));
            SheetRow(row, cells).WriteTo(xml);
        }
        xml.WriteEndElement();
        if (rows > 0) new XElement(S+"tableParts",new XAttribute("count",1),
            new XElement(S+"tablePart",new XAttribute(R+"id","rId1"))).WriteTo(xml);
        xml.WriteEndElement();
    }

    private static XElement Number(string address, double value) => new(S+"c",new XAttribute("r",address),new XElement(S+"v",value));

    private static void WriteEventSheet(ZipArchive book, int id, IEnumerable<EventRow> events)
    {
        using var stream = book.CreateEntry($"xl/worksheets/sheet{id}.xml", CompressionLevel.Fastest).Open();
        using var xml = XmlWriter.Create(stream);
        xml.WriteStartElement("worksheet", S.NamespaceName);
        new XElement(S+"cols",ColumnWidth(1,1,13),ColumnWidth(2,4,25),ColumnWidth(5,5,30),ColumnWidth(6,12,21)).WriteTo(xml);
        xml.WriteStartElement("sheetData", S.NamespaceName);
        string[] labels = ["Event ID", "Event", "Affected equipment", "State", "Time UTC", "Seconds since Play",
            "Simulation minutes", "Planned end (sim min)", "Amount", "Units", "Extra users", "Random seed"];
        SheetRow(1,labels.Select((label,index)=>Text(Column(index+1)+"1",label,1)),24).WriteTo(xml);
        int row = 2;
        foreach (var e in events)
        {
            SheetRow(row,[Number("A"+row,e.Id),Text("B"+row,e.Type),Text("C"+row,e.Target),Text("D"+row,e.State),
                Text("E"+row,e.Utc),Number("F"+row,e.Elapsed),Number("G"+row,e.Simulation/60),Number("H"+row,e.PlannedEnd/60),
                Number("I"+row,e.Amount),Text("J"+row,e.Units),Number("K"+row,e.Users),Number("L"+row,e.Seed)]).WriteTo(xml);
            row++;
        }
        xml.WriteEndElement();
        if (row > 2) new XElement(S+"autoFilter",new XAttribute("ref",$"A1:L{row-1}")).WriteTo(xml);
        xml.WriteEndElement();
    }

    private static int WriteOverview(ZipArchive book, int id, string log, List<string> heading, int count, HashSet<string> chartable)
    {
        using var stream = book.CreateEntry($"xl/worksheets/sheet{id}.xml", CompressionLevel.Fastest).Open();
        using var xml = XmlWriter.Create(stream);
        xml.WriteStartElement("worksheet", S.NamespaceName);
        xml.WriteStartElement("sheetData", S.NamespaceName);
        int[] indexes = Enumerable.Range(6,heading.Count-6).Where(i=>chartable.Contains(heading[i])).ToArray();
        bool[] usePeak = indexes.Select(i => heading[i].StartsWith("Random_",StringComparison.Ordinal) ||
            heading[i] == "Extra_Simulated_Users").ToArray();
        SheetRow(1, new[]{Text("C1","Transcurrido_s",1)}.Concat(indexes.Select(i=>Text(Column(i+1)+"1",heading[i],1))),24).WriteTo(xml);
        double?[] values = new double?[indexes.Length];
        int stride = (count-1) / OverviewPoints + 1;
        int seen = 0, row = 2;
        foreach (string line in File.ReadLines(log).Where(line=>line.StartsWith("{\"kind\":\"Muestra\"",StringComparison.Ordinal)))
        {
            using var doc = JsonDocument.Parse(line);
            var record = doc.RootElement;
            var readings = record.GetProperty("payload").GetProperty("values");
            for (int i = 0; i < indexes.Length; i++)
            {
                double? reading = readings.TryGetProperty(heading[indexes[i]],out var field) && field.ValueKind==JsonValueKind.Number ?
                    field.GetDouble() : null;
                if (!usePeak[i] || !values[i].HasValue || reading > values[i]) values[i] = reading;
            }
            if (++seen % stride != 0 && seen < count) continue;
            var cells = new List<XElement> {Number("C"+row,record.GetProperty("elapsedSeconds").GetDouble())};
            for (int i = 0; i < indexes.Length; i++)
                if (values[i] is double value) cells.Add(Number(Column(indexes[i]+1)+row,value));
            SheetRow(row++,cells).WriteTo(xml);
            Array.Clear(values);
        }
        xml.WriteEndElement();
        xml.WriteEndElement();
        return row-2;
    }

    private static XElement Chart(string title, string unit, string[] fields, List<string> heading, string sheet, int end)
    {
        var line = new XElement(C+"scatterChart", Val("scatterStyle","line"));
        for (int i = 0; i < fields.Length; i++)
        {
            string column = Column(heading.IndexOf(fields[i]) + 1);
            line.Add(new XElement(C+"ser",Val("idx",i),Val("order",i),
                new XElement(C+"tx",new XElement(C+"v",fields[i])),
                new XElement(C+"xVal",new XElement(C+"numRef",new XElement(C+"f",$"'{sheet}'!$C$2:$C${end}"))),
                new XElement(C+"yVal",new XElement(C+"numRef",new XElement(C+"f",$"'{sheet}'!${column}$2:${column}${end}")))));
        }
        line.Add(Val("axId",10),Val("axId",20));
        return new XElement(C+"chartSpace",new XAttribute(XNamespace.Xmlns+"a",A),
            new XElement(C+"chart", ChartTitle(title),
                new XElement(C+"plotArea",new XElement(C+"layout"),line,
                    Axis(10,"b","Tiempo desde Play (s)",20),Axis(20,"l",unit,10)),
                fields.Length > 1 ? new XElement(C+"legend",Val("legendPos","b")) : null,
                Val("dispBlanksAs","gap")));
    }

    private static XElement Axis(int id, string position, string title, int crosses) =>
        new(C+"valAx",Val("axId",id),new XElement(C+"scaling",Val("orientation","minMax")),Val("axPos",position),
            ChartTitle(title),new XElement(C+"numFmt",new XAttribute("formatCode","0.0"),new XAttribute("sourceLinked","0")),
            Val("tickLblPos","nextTo"),Val("crossAx",crosses),Val("crosses","autoZero"));

    private static XElement ChartTitle(string text) => new(C+"title",new XElement(C+"tx",
        new XElement(C+"rich",new XElement(A+"bodyPr"),new XElement(A+"lstStyle"),
            new XElement(A+"p", new XElement(A+"r",new XElement(A+"t",text))))));

    private static XElement ChartAnchor(int index, string title)
    {
        int x = index % 2 * 6, y = 10 + index / 2 * 19;
        XElement Point(string tag,int col,int row) => new(D+tag,new XElement(D+"col",col),new XElement(D+"colOff",0),
            new XElement(D+"row",row),new XElement(D+"rowOff",0));
        return new XElement(D+"twoCellAnchor",Point("from",x,y),Point("to",x+6,y+18),
            new XElement(D+"graphicFrame",new XAttribute("macro",""),
                new XElement(D+"nvGraphicFramePr",new XElement(D+"cNvPr",new XAttribute("id",index+1),new XAttribute("name",title)),
                    new XElement(D+"cNvGraphicFramePr")),
                new XElement(D+"xfrm",new XElement(A+"off",new XAttribute("x",0),new XAttribute("y",0)),
                    new XElement(A+"ext",new XAttribute("cx",0),new XAttribute("cy",0))),
                new XElement(A+"graphic",new XElement(A+"graphicData",new XAttribute("uri",C.NamespaceName),
                    new XElement(C+"chart",new XAttribute(R+"id",$"rId{index+1}"))))),
            new XElement(D+"clientData"));
    }

    private static XElement Table(int id, IReadOnlyList<string> heading, int rows)
    {
        string range = $"A1:{Column(heading.Count)}{rows+1}";
        return new(S+"table",new XAttribute("id",id),new XAttribute("name",$"Registro_{id}"),
            new XAttribute("displayName",$"Registro_{id}"),new XAttribute("ref",range),new XAttribute("totalsRowShown",0),
            new XElement(S+"autoFilter",new XAttribute("ref",range)),
            new XElement(S+"tableColumns",new XAttribute("count",heading.Count),heading.Select((name,i) =>
                new XElement(S+"tableColumn",new XAttribute("id",i+1),new XAttribute("name",name)))),
            new XElement(S+"tableStyleInfo",new XAttribute("name","TableStyleMedium2"),new XAttribute("showRowStripes",1)));
    }

    private static XElement Styles() => XElement.Parse($"""
        <styleSheet xmlns="{S}">
          <fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><color rgb="FFFFFFFF"/><sz val="11"/><name val="Calibri"/></font></fonts>
          <fills count="3"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FF18314D"/><bgColor indexed="64"/></patternFill></fill></fills>
          <borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>
          <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
          <cellXfs count="2"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyAlignment="1"><alignment wrapText="1" vertical="center"/></xf></cellXfs>
          <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
        </styleSheet>
        """);

    private static XElement? Cell(string address, JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => Text(address,value.GetString()!),
        JsonValueKind.Number => new XElement(S+"c",new XAttribute("r",address),new XElement(S+"v",value.GetRawText())),
        JsonValueKind.True or JsonValueKind.False => new XElement(S+"c",new XAttribute("r",address),new XAttribute("t","b"),
            new XElement(S+"v",value.GetBoolean()?1:0)),
        _ => null
    };
    private static XElement Text(string address, string value, int style = 0) => new(S+"c", new XAttribute("r",address),
        new XAttribute("t","inlineStr"),new XAttribute("s",style),new XElement(S+"is",new XElement(S+"t",value)));
    private static XElement SheetRow(int row, IEnumerable<XElement?> cells, int? height = null) => new(S+"row",
        new XAttribute("r",row),height.HasValue ? new XAttribute("ht",height.Value) : null,
        height.HasValue ? new XAttribute("customHeight",1) : null,cells);
    private static XElement ColumnWidth(int begin,int end,int width) => new(S+"col",new XAttribute("min",begin),
        new XAttribute("max",end),new XAttribute("width",width),new XAttribute("customWidth",1));
    private static XElement Sheet(string name, int id) => new(S+"sheet",new XAttribute("name",name),new XAttribute("sheetId",id),
        new XAttribute(R+"id",$"rId{id}"));
    private static XElement Part(string path,string mime) => new(T+"Override",new XAttribute("PartName",path),
        new XAttribute("ContentType","application/vnd.openxmlformats-officedocument.spreadsheetml."+mime+"+xml"));
    private static XElement Relations(params (string Id,string Type,string Target)[] links) => new(P+"Relationships",links.Select(link =>
        new XElement(P+"Relationship",new XAttribute("Id",link.Id),new XAttribute("Type",R.NamespaceName+"/"+link.Type),
            new XAttribute("Target",link.Target))));
    private static XElement Val(string name, object value) => new(C+name,new XAttribute("val",value));
    private static void Add(ZipArchive book, string name, XElement data)
    {
        using var stream = book.CreateEntry(name,CompressionLevel.Fastest).Open();
        data.Save(stream);
    }
    private static string Column(int index)
    {
        string name = "";
        while (index > 0)
        {
            index--;
            name = (char)('A'+index%26) + name;
            index /= 26;
        }
        return name;
    }
}
