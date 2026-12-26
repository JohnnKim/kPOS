using Microsoft.Data.Sqlite;

namespace Kpos;

internal sealed class OnlineOrdersForm : PosForm
{
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 10000 };
    protected override void Dispose(bool disposing)
    {
        if (disposing) refresh.Dispose();
        base.Dispose(disposing);
    }

    public OnlineOrdersForm(RegisterData data)
    {
        Text = "Pickup & Delivery";
        ClientSize = new Size(1040,620);
        MinimumSize = new Size(700,440);
        StartPosition = FormStartPosition.CenterParent;
        Font = PosView.Text(11);
        BackColor = PosView.Canvas;
        var layout = new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=1,RowCount=4,Padding=new Padding(12) };
        foreach (var style in new[]{new RowStyle(SizeType.AutoSize),new RowStyle(SizeType.Percent,65),
            new RowStyle(SizeType.Percent,35),new RowStyle(SizeType.AutoSize)}) layout.RowStyles.Add(style);
        var bar = new FlowLayoutPanel { AutoSize=true,Dock=DockStyle.Fill };
        var mode = new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList,Width=180 };
        mode.Items.AddRange(["Current","History"]);
        mode.SelectedIndex=0;
        var previous=PosView.Button("Previous",size:10);
        var next=PosView.Button("Next",size:10);
        var reload=PosView.Button("Refresh",size:10);
        var complete=PosView.Button("Completed",size:10);
        var cancel=PosView.Button("Cancel order",size:10);
        foreach(var button in new[]{previous,next,reload,complete,cancel}) { button.AutoSize=true;button.MinimumSize=new Size(118,36); }
        bar.Controls.AddRange([mode,previous,next,reload]);
        var table=new DataGridView { Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,
            RowHeadersVisible=false,MultiSelect=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,
            AutoGenerateColumns=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,BackgroundColor=Color.White,
            ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize };
        table.RowTemplate.Height=34;
        foreach(var name in new[]{"Reference","Received","Type","Customer","Total","HoldUntil","Status"})
            table.Columns.Add(new DataGridViewTextBoxColumn { DataPropertyName=name,HeaderText=name=="HoldUntil"?"Hold until":name,
                MinimumWidth=name is "Received" or "HoldUntil"?145:96,FillWeight=name is "Received" or "HoldUntil" or "Customer"?150:100,
                DefaultCellStyle=new DataGridViewCellStyle { Format=name=="Total"?"C2":name is "Received" or "HoldUntil"?"MM/dd HH:mm":"" } });
        var detail=new TextBox { Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical,BackColor=Color.White };
        var actions=new FlowLayoutPanel { AutoSize=true,Dock=DockStyle.Fill };
        actions.Controls.AddRange([complete,cancel,new Label { AutoSize=true,Text="Ring the sale once before marking completed.",Padding=new Padding(4,9,0,0) }]);
        layout.Controls.Add(bar); layout.Controls.Add(table); layout.Controls.Add(detail); layout.Controls.Add(actions);
        Controls.Add(layout);
        int offset=0;
        OnlineRow? Selected()=>table.CurrentRow?.DataBoundItem as OnlineRow;
        void Reload()
        {
            var id=Selected()?.Id;
            try
            {
                var rows=data.OnlineOrders(mode.SelectedIndex==1,offset);
                if(table.DataSource is List<OnlineRow> old && old.SequenceEqual(rows) && rows.Count>0 &&
                    (complete.Enabled || mode.SelectedIndex==1)) return;
                table.DataSource=rows;
                int index=rows.FindIndex(r=>r.Id==id);
                if(index>=0) table.CurrentCell=table[0,index];
                previous.Enabled=offset>0;
                next.Enabled=rows.Count==100;
                complete.Enabled=cancel.Enabled=mode.SelectedIndex==0 && rows.Count>0;
                if(rows.Count==0) detail.Text="No orders on this page.";
            }
            catch(SqliteException e) { detail.Text=e.Message;complete.Enabled=cancel.Enabled=false; }
        }
        void CloseRequest(bool done)
        {
            if(Selected() is not OnlineRow order) return;
            var prompt=done?"Sale already rung up? Complete ":"Cancel and release the hold for ";
            if(MessageBox.Show(this,prompt+order.Reference+"?",Text,MessageBoxButtons.YesNo)!=DialogResult.Yes) return;
            try { data.CloseOnlineOrder(order.Id,done); }
            catch(SqliteException e) { MessageBox.Show(this,e.Message,Text); }
            Reload();
        }
        table.SelectionChanged+=(_,_)=>detail.Text=Selected()?.Details??"";
        mode.SelectedIndexChanged+=(_,_)=>{offset=0;Reload();};
        previous.Click+=(_,_)=>{offset-=100;Reload();};
        next.Click+=(_,_)=>{offset+=100;Reload();};
        reload.Click+=(_,_)=>Reload();
        complete.Click+=(_,_)=>CloseRequest(true);
        cancel.Click+=(_,_)=>CloseRequest(false);
        refresh.Tick+=(_,_)=>Reload();
        Shown+=(_,_)=>{Reload();refresh.Start();};
    }
}
