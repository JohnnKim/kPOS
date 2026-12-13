using System.Runtime.CompilerServices;

namespace Kpos;

// Resizes one logical layout instead of independently stretching its axes.
internal sealed class ProportionalLayout : IDisposable
{
    private readonly Control root;
    private readonly Dictionary<Control,(string Family,float Size,FontStyle Style)> fonts=[];
    private readonly Dictionary<DataGridView,GridSize> grids=[];
    private readonly Dictionary<(string,float,FontStyle),Font> owned=[];
    // A cell style's equality and hash change when its font changes. Keep the original by instance.
    private readonly ConditionalWeakTable<DataGridViewCellStyle, CellFont> cellFonts = new();
    private sealed record CellFont(string Family, float Size, FontStyle Style);
    private sealed record Metrics(Padding Margin,Padding Padding,Size Minimum,int? InputWidth,float[] Rows,float[] Columns);
    private readonly Dictionary<Control,Metrics> metrics=[];
    private readonly Dictionary<Control,Size> fixedLabels=[];
    private double scale=1;
    internal double AppliedScale => scale;
    private bool applying;
    private bool applied;
    private sealed record GridSize(int Row, int MinimumRow,int Header, Dictionary<DataGridViewColumn,(int Width,int Minimum)> Columns);
    internal ProportionalLayout(Control root){this.root=root;Capture(root);}
    private void Capture(Control control)
    {
        if(!fonts.ContainsKey(control))
        {
            Font font=control.Font;
            bool explicitFont=System.ComponentModel.TypeDescriptor.GetProperties(control)["Font"]?.ShouldSerializeValue(control)??false;
            fonts[control]=(font.FontFamily.Name,explicitFont?font.Size:(float)(font.Size/scale),font.Style);
            control.ControlAdded+=Added;
            if(control is RegisterClock)fixedLabels[control]=control.Size;
            int? inputWidth = control.Dock == DockStyle.None && control is ComboBox or DateTimePicker or NumericUpDown or TextBox
                && (control.Anchor & AnchorStyles.Right) == 0 ? control.Width : null;
            metrics[control]=new(control.Margin,control.Padding,control.MinimumSize,inputWidth,
                control is TableLayoutPanel rows?rows.RowStyles.Cast<RowStyle>().Select(row=>row.SizeType==SizeType.Absolute?row.Height:-1).ToArray():[],
                control is TableLayoutPanel columns?columns.ColumnStyles.Cast<ColumnStyle>().Select(column=>column.SizeType==SizeType.Absolute?column.Width:-1).ToArray():[]);
        }
        // DataGridView columns do not follow the initial compact Control.Scale.
        // Keep their reference widths in the same coordinate system as the canvas.
        if(control is DataGridView table)
        {
            if (!grids.TryGetValue(table, out GridSize? size))
            {
                size = new(table.RowTemplate.Height, table.RowTemplate.MinimumHeight, table.ColumnHeadersHeight, []);
                grids.Add(table, size);
            }
            foreach (DataGridViewColumn column in size.Columns.Keys.Where(column => column.DataGridView != table).ToArray())
                size.Columns.Remove(column);
            foreach (DataGridViewColumn column in table.Columns)
                size.Columns.TryAdd(column, ((int)Math.Round(column.Width * PosView.CompactScale),
                    (int)Math.Round(column.MinimumWidth * PosView.CompactScale)));
            foreach(var style in new[]{table.DefaultCellStyle,table.ColumnHeadersDefaultCellStyle}.Concat(table.Columns.Cast<DataGridViewColumn>().SelectMany(column=>new[]{column.DefaultCellStyle,column.HeaderCell.Style})))
                if (style.Font is Font font && !cellFonts.TryGetValue(style, out _))
                    cellFonts.Add(style, new(font.FontFamily.Name, font.Size, font.Style));
        }
        if(control is not DataGridView)foreach(Control child in control.Controls)Capture(child);
    }
    private void Added(object? sender,ControlEventArgs e)
    {
        if(applying||sender is DataGridView||e.Control is null||e.Control is HScrollBar or VScrollBar||fonts.ContainsKey(e.Control))return;
        applying=true;
        try{e.Control.Scale(new SizeF(PosView.CompactScale,PosView.CompactScale));Capture(e.Control);e.Control.Scale(new SizeF((float)scale,(float)scale));ApplyFonts(e.Control);}
        finally{applying=false;}
    }
    internal void Apply(double factor)
    {
        if(applying||applied&&Math.Abs(scale-factor)<.002)return;
        applying=true;
        PosView.SuspendLayoutTree(root);
        try
        {
            Capture(root);
            float relative=(float)(factor/scale);root.Scale(new SizeF(relative,relative));scale=factor;applied=true;
            foreach(var (control,original) in metrics.Where(pair=>!pair.Key.IsDisposed))
            {
                Padding Resize(Padding padding)=>new((int)Math.Round(padding.Left*scale),(int)Math.Round(padding.Top*scale),(int)Math.Round(padding.Right*scale),(int)Math.Round(padding.Bottom*scale));
                control.Margin=Resize(original.Margin);control.Padding=Resize(original.Padding);
                if(control is not AmountLabel)control.MinimumSize=new((int)Math.Round(original.Minimum.Width*scale),(int)Math.Round(original.Minimum.Height*scale));
                if (original.InputWidth is int width) control.Width = (int)Math.Round(width * scale);
                if(control is TableLayoutPanel table)
                {
                    for(int i=0;i<Math.Min(original.Rows.Length,table.RowStyles.Count);i++)if(original.Rows[i]>=0)table.RowStyles[i].Height=(float)(original.Rows[i]*scale);
                    for(int i=0;i<Math.Min(original.Columns.Length,table.ColumnStyles.Count);i++)if(original.Columns[i]>=0)table.ColumnStyles[i].Width=(float)(original.Columns[i]*scale);
                }
            }
            foreach(var (control,size) in fixedLabels.Where(pair=>!pair.Key.IsDisposed))control.Size=new((int)Math.Round(size.Width*scale),(int)Math.Round(size.Height*scale));
            ApplyFonts(root);
            float cellMinimum = 1f * 96 / root.DeviceDpi;
            foreach (var (style, font) in cellFonts)
                style.Font = FontFor(font.Family, Math.Max(cellMinimum, (float)Math.Round(font.Size * scale, 2)), font.Style);
            foreach(var (grid,size) in grids.Where(pair=>!pair.Key.IsDisposed))
            {
                grid.RowTemplate.MinimumHeight = Math.Max(18, (int)Math.Round(size.MinimumRow * scale));
                grid.RowTemplate.Height = Math.Max(grid.RowTemplate.MinimumHeight, (int)Math.Round(size.Row * scale));
                if (grid.ColumnHeadersHeightSizeMode != DataGridViewColumnHeadersHeightSizeMode.AutoSize)
                    grid.ColumnHeadersHeight = Math.Max(24, (int)Math.Round(size.Header * scale));
                foreach(var (column,dimensions) in size.Columns.Where(pair=>pair.Key.DataGridView==grid))
                {
                    column.MinimumWidth=Math.Max(2,(int)Math.Round(dimensions.Minimum*scale));
                    if(column.AutoSizeMode==DataGridViewAutoSizeColumnMode.None || column.AutoSizeMode==DataGridViewAutoSizeColumnMode.NotSet && grid.AutoSizeColumnsMode==DataGridViewAutoSizeColumnsMode.None)column.Width=Math.Max(column.MinimumWidth,(int)Math.Round(dimensions.Width*scale));
                }
                if (grid.AutoSizeRowsMode == DataGridViewAutoSizeRowsMode.None)
                {
                    // Avoid materializing entire virtual product lists during a resize.
                    if (grid.VirtualMode) continue;
                    foreach (DataGridViewRow row in grid.Rows)
                    {
                        row.MinimumHeight = grid.RowTemplate.MinimumHeight;
                        row.Height = grid.RowTemplate.Height;
                    }
                }
                else if (grid.IsHandleCreated) grid.AutoResizeRows(grid.AutoSizeRowsMode);
            }
        }
        finally{PosView.ResumeLayoutTree(root);applying=false;}
    }
    private void ApplyFonts(Control control)
    {
        if(control.IsDisposed)return;
        if(control is AmountLabel amount)amount.SetViewScale(scale);
        else if(fonts.TryGetValue(control,out var original))
        {
            float minimum = 1f * 96 / root.DeviceDpi;
            var key=(original.Family,Math.Max(minimum,(float)Math.Round(original.Size*scale,2)),original.Style);
            if(!owned.TryGetValue(key,out Font? font)){font=new Font(key.Family,key.Item2,key.Style);owned[key]=font;}
            control.Font=font;
            if (control is ComboBox { DrawMode: DrawMode.Normal } combo)
                combo.Height = combo.PreferredHeight;
        }
        foreach(Control child in control.Controls)ApplyFonts(child);
    }
    private Font FontFor(string family,float size,FontStyle style)
    {var key=(family,size,style);if(!owned.TryGetValue(key,out var font)){font=new Font(family,size,style);owned[key]=font;}return font;}
    internal void DpiChanged(double ratio)
    {
        foreach(var control in fixedLabels.Keys.ToArray()){var size=fixedLabels[control];fixedLabels[control]=new((int)Math.Round(size.Width*ratio),(int)Math.Round(size.Height*ratio));}
        foreach(var control in metrics.Keys.ToArray())
        {
            var value=metrics[control];Padding Resize(Padding p)=>new((int)Math.Round(p.Left*ratio),(int)Math.Round(p.Top*ratio),(int)Math.Round(p.Right*ratio),(int)Math.Round(p.Bottom*ratio));
            metrics[control]=new(Resize(value.Margin),Resize(value.Padding),new((int)Math.Round(value.Minimum.Width*ratio),(int)Math.Round(value.Minimum.Height*ratio)),value.InputWidth is int width ? (int)Math.Round(width * ratio) : null,value.Rows.Select(size=>size<0?size:(float)(size*ratio)).ToArray(),value.Columns.Select(size=>size<0?size:(float)(size*ratio)).ToArray());
        }
foreach(var grid in grids.Keys.ToArray()){var old=grids[grid];grids[grid]=new((int)(old.Row*ratio),(int)(old.MinimumRow*ratio),(int)(old.Header*ratio),old.Columns.ToDictionary(pair=>pair.Key,pair=>((int)(pair.Value.Width*ratio),(int)(pair.Value.Minimum*ratio))));}}
    public void Dispose(){foreach(var font in owned.Values)font.Dispose();owned.Clear();}
}
