// ScheduleForm.cs - small plain "Zamanlama" dialog (standard Windows look)
using System;
using System.Drawing;
using System.Windows.Forms;

class ScheduleForm : Form
{
    public PaketState Result;
    CheckBox[] use = new CheckBox[6];
    ComboBox[] from = new ComboBox[6];
    ComboBox[] to = new ComboBox[6];

    public ScheduleForm(PaketState st)
    {
        Result = st;
        Text = "Lumetra Akıllı Widget'lar - Zamanlama";
        Font = new Font("Segoe UI", 9f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterScreen;
        try { Icon = new Icon(typeof(ScheduleForm).Assembly.GetManifestResourceStream("paket.ico")); } catch { }
        ClientSize = new Size(470, 330);

        Label info = new Label(); info.AutoSize = false; info.SetBounds(16, 12, 440, 48);
        info.Text = "Her bileşen için açılış ve kapanış saatini seçin. Zamanlama her saat başı ve Windows açılışında uygulanır.\nÇıkış yaptığınız bileşen, siz Aç diyene kadar zamanlamayla açılmaz.";
        Controls.Add(info);

        string[] hdr = { "Bileşen", "Zamanlama", "Açılış", "Kapanış" };
        int[] hx = { 16, 190, 290, 380 };
        for (int i = 0; i < 4; i++) { Label l = new Label(); l.Text = hdr[i]; l.Font = new Font(Font, FontStyle.Bold); l.AutoSize = true; l.Location = new Point(hx[i], 66); Controls.Add(l); }

        for (int i = 0; i < 6; i++)
        {
            WState w = st.widgets[PaketState.Ids[i]];
            int y = 92 + i * 30;
            Label n = new Label(); n.Text = PaketState.Names[i]; n.AutoSize = true; n.Location = new Point(16, y + 4); Controls.Add(n);
            use[i] = new CheckBox(); use[i].Text = "Kullan"; use[i].AutoSize = true; use[i].Location = new Point(190, y + 3); use[i].Checked = w.sched; Controls.Add(use[i]);
            from[i] = HourBox(290, y, w.from); to[i] = HourBox(380, y, w.to);
            int ii = i;
            use[i].CheckedChanged += delegate { from[ii].Enabled = to[ii].Enabled = use[ii].Checked; };
            from[i].Enabled = to[i].Enabled = w.sched;
        }

        Button ok = new Button(); ok.Text = "Kaydet"; ok.SetBounds(280, 290, 84, 28); ok.DialogResult = DialogResult.OK;
        Button cancel = new Button(); cancel.Text = "İptal"; cancel.SetBounds(372, 290, 84, 28); cancel.DialogResult = DialogResult.Cancel;
        Controls.Add(ok); Controls.Add(cancel); AcceptButton = ok; CancelButton = cancel;
        ok.Click += delegate { Save(); };
    }

    ComboBox HourBox(int x, int y, int val)
    {
        ComboBox c = new ComboBox(); c.DropDownStyle = ComboBoxStyle.DropDownList; c.SetBounds(x, y, 78, 24);
        for (int h = 0; h < 24; h++) c.Items.Add(h.ToString("00") + ":00");
        c.SelectedIndex = Math.Max(0, Math.Min(23, val));
        Controls.Add(c); return c;
    }

    void Save()
    {
        for (int i = 0; i < 6; i++)
        {
            WState w = Result.widgets[PaketState.Ids[i]];
            w.sched = use[i].Checked; w.from = from[i].SelectedIndex; w.to = to[i].SelectedIndex;
        }
    }
}
