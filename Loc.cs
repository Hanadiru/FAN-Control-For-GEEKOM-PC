using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace FanControl;

/// <summary>
/// Japanese / English UI text. Japanese is the source language: every UI string is written in
/// Japanese in the code and XAML and doubles as the key; <see cref="T"/> returns the English text
/// when English is selected. <see cref="Translate"/> walks a window and swaps the static texts in
/// place, so the language can change without restarting.
/// </summary>
internal static class Loc
{
    public const string Ja = "ja", En = "en";

    public static string Lang { get; private set; } = Ja;
    public static bool IsEnglish => Lang == En;
    public static event Action? Changed;

    /// <summary>null / unknown = follow the Windows display language.</summary>
    public static void Set(string? lang)
    {
        var resolved = lang is Ja or En ? lang
                     : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == Ja ? Ja : En;
        if (resolved == Lang) return;
        Lang = resolved;
        Changed?.Invoke();
    }

    public static string T(string ja) => IsEnglish && En_.TryGetValue(ja, out var en) ? en : ja;

    public static string F(string jaFormat, params object?[] args) => string.Format(CultureInfo.InvariantCulture, T(jaFormat), args);

    /// <summary>Re-translates TextBlock texts, string contents and tooltips below <paramref name="root"/>.</summary>
    public static void Translate(DependencyObject root)
    {
        switch (root)
        {
            case TextBlock tb when Map(tb, KeyProperty, tb.Text) is string s: tb.Text = s; break;
            case ContentControl cc when cc.Content is string c && Map(cc, KeyProperty, c) is string s: cc.Content = s; break;
        }
        if (root is FrameworkElement fe)
        {
            if (fe.ToolTip is string tip && Map(fe, TipKeyProperty, tip) is string ts) fe.ToolTip = ts;
            else if (fe.ToolTip is TextBlock ttb && Map(ttb, KeyProperty, ttb.Text) is string tts) ttb.Text = tts;
        }
        foreach (var child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject d) Translate(d);
    }

    // The Japanese source text is remembered on each element the first time it is translated, so
    // switching back and forth never guesses from the displayed text (e.g. the "Auto" mode button
    // is not the translation of 自動 and is left alone).
    private static readonly DependencyProperty KeyProperty =
        DependencyProperty.RegisterAttached("LocKey", typeof(string), typeof(Loc));
    private static readonly DependencyProperty TipKeyProperty =
        DependencyProperty.RegisterAttached("LocTipKey", typeof(string), typeof(Loc));

    /// <summary>The current-language version of the element's text, or null when there is nothing to change.</summary>
    private static string? Map(DependencyObject owner, DependencyProperty keyProperty, string? current)
    {
        if (string.IsNullOrEmpty(current)) return null;
        var key = owner.GetValue(keyProperty) as string;
        bool stillOurs = key != null && (current == key || (En_.TryGetValue(key, out var en) && current == en));
        if (!stillOurs)
        {
            if (!En_.ContainsKey(current)) return null;   // not a UI string (numbers, names, …)
            key = current;
            owner.SetValue(keyProperty, key);
        }
        var target = T(key!);
        return target == current ? null : target;
    }

    private static readonly Dictionary<string, string> En_ = new()
    {
        // ---- header / main view
        ["常に手前に表示"] = "Always on top",
        ["トレイに格納（終了はトレイメニューから）"] = "Hide to tray (exit from the tray menu)",
        ["管理者として再起動"] = "Restart as admin",
        ["管理者権限が必要です。"] = "Administrator rights are required.",
        ["制御温度"] = "Control temp",
        ["詳細設定を開く"] = "Open details",
        ["詳細設定を閉じる"] = "Close details",
        ["カーブ / カスタム"] = "Curve / Custom",
        ["設定"] = "Settings",
        ["初期値に戻す"] = "Reset",
        ["CUSTOM · ファン個別"] = "CUSTOM · PER FAN",
        ["Custom モードで変更できます"] = "Change these in Custom mode",
        ["手動はスライダーの値で固定"] = "Manual holds the slider speed",
        ["自動"] = "Auto",
        ["手動"] = "Manual",
        ["カーブ"] = "Curve",
        ["センサー"] = "Sensors",
        ["カーブが参照する温度 · -- は取得不可"] = "Temp the curve follows · -- = unavailable",
        ["× でトレイに格納。終了はトレイの右クリックメニューから（ファンは EC 自動制御に戻ります）。"] =
            "× hides to the tray. Exit from the tray icon's right-click menu (fans go back to EC automatic control).",
        ["SILENT カーブ"] = "SILENT CURVE",
        ["PERFORMANCE カーブ"] = "PERFORMANCE CURVE",
        ["CUSTOM カーブ（「カーブ」設定のファン）"] = "CUSTOM CURVE (fans set to Curve)",
        ["Auto では EC が内蔵の制御で回転数を決めます"] = "In Auto the EC sets the fan speed with its built-in control",
        ["Auto は EC の内蔵制御のため、カーブは使いません"] = "Auto uses the EC's built-in control; no curve",
        ["下の FAN を「カーブ」にすると編集できます"] = "Set a fan below to Curve to edit this",
        ["点をドラッグして編集 · オレンジの線は現在の制御温度"] = "Drag points to edit · orange line = control temp",
        ["{0} °C 到達 — {1} °C に下がるまで全ファン 100%"] = "Reached {0} °C — all fans at 100% until {1} °C",
        ["取得不可"] = "Unavailable",
        ["最高値"] = "Hottest",
        ["最高値 · {0}"] = "Hottest · {0}",
        ["目標 {0}"] = "Target {0}",
        ["未接続"] = "Not connected",
        ["EC エラー"] = "EC error",
        ["EC が応答しません（{0}）。設定タブで I/O ポートを確認してください。"] = "The EC is not responding ({0}). Check the I/O port in Settings.",
        ["EC が応答しません（I/O ポート設定を確認してください）"] = "The EC is not responding (check the I/O port setting)",
        ["ログファイルを作成できません: {0}"] = "Cannot create the log file: {0}",
        ["自動起動の登録には管理者権限が必要です。"] = "Registering autostart requires administrator rights.",
        ["自動起動の設定に失敗: {0}"] = "Failed to set autostart: {0}",
        ["inpoutx64.dll が見つかりません:\n{0}"] = "inpoutx64.dll was not found:\n{0}",
        ["inpoutx64.dll の読み込みに失敗しました（Win32 エラー {0}: {1}）\n{2}"] = "Failed to load inpoutx64.dll (Win32 error {0}: {1})\n{2}",
        ["inpoutx64 ドライバを開けませんでした（管理者として実行しているか確認してください）。"] = "Could not open the inpoutx64 driver (make sure the app runs as administrator).",
        ["ドライバ初期化エラー: {0}"] = "Driver initialisation error: {0}",
        ["予期しないエラーが発生したため終了します。ファンは EC 自動制御に戻しました。\n\n詳細: {0}"] =
            "An unexpected error occurred and the app will close. The fans have been returned to EC automatic control.\n\nDetails: {0}",

        // ---- mode hints (tray menu)
        ["EC 標準"] = "EC default",
        ["静音 · 最大 50%"] = "Quiet · max 50%",
        ["冷却優先"] = "Cooling first",
        ["ファン個別"] = "Per fan",
        ["モード"] = "Mode",
        ["ウィジェットを隠す"] = "Hide widget",
        ["ウィジェットを表示"] = "Show widget",
        ["終了"] = "Exit",
        ["ファンを EC 自動制御に戻します"] = "Returns the fans to EC automatic control",
        ["設定を開く"] = "Open settings",
        ["カーブ・カスタム・各種設定"] = "Curves, custom fans, settings",
        ["標準表示に切り替え"] = "Switch to standard widget",
        ["トレイに格納"] = "Hide to tray",
        ["メニュー（設定・表示の切り替え・終了）"] = "Menu (settings, widget style, exit)",
        ["クリックで詳細ウィンドウを開きます"] = "Click to open the full window",
        ["クリックで管理者として再起動します"] = "Click to restart as administrator",
        ["緊急 100%"] = "Emergency 100%",
        ["管理者として再起動（ファンの制御には管理者権限が必要です）"] = "Restart as administrator (needed to control the fans)",
        ["リンクになっているため使用しません: {0}"] = "Not used because it is a link: {0}",
        ["想定外の場所のため使用しません: {0}"] = "Not used because of an unexpected location: {0}",
        ["ファイルを開けません: {0}"] = "Cannot open the file: {0}",
        ["自動起動は管理者権限で起動するため、管理者以外も書き換えられる場所（{0}）からは登録できません。インストーラーで入れるか、C:\\Program Files などに置いてください。"] =
            "Auto-start runs the app as administrator, so it cannot be registered from a place others than administrators can change ({0}). Use the installer, or put the app in C:\\Program Files or similar.",

        // ---- settings rows
        ["I/O ポート"] = "I/O port",
        ["再接続"] = "Reconnect",
        ["ヒステリシス"] = "Hysteresis",
        ["温度の平均化"] = "Temperature averaging",
        ["オフ"] = "Off",
        ["{0} 秒"] = "{0} s",
        ["緊急 100% 温度"] = "Emergency 100% temp",
        ["緊急解除の目標温度"] = "Emergency release temp",
        ["ウィジェット"] = "Widget",
        ["標準"] = "Standard",
        ["コンパクト"] = "Compact",
        ["テーマ"] = "Theme",
        ["システム"] = "System",
        ["ライト"] = "Light",
        ["ダーク"] = "Dark",
        ["背景の透明度"] = "Background transparency",
        ["不透明"] = "Opaque",
        ["ログオン時に自動起動"] = "Start at sign-in",
        ["動作ログを記録"] = "Record activity log",
        ["フォルダ"] = "Folder",

        // ---- settings tooltips
        ["EC（ファンを制御するチップ）と通信するポートです。GEEKOM A9 Mega（AMD）は 0x662 / 0x666。変更したら「再接続」を押してください。"] =
            "Port used to talk to the EC (the chip that drives the fans). The GEEKOM A9 Mega (AMD) uses 0x662 / 0x666. Press Reconnect after changing it.",
        ["温度がこの幅以上（上がるときも下がるときも）変化するまで、回転数を変えません。センサーの細かな揺れで回転数が上下するのを防ぎます。Silent / Performance / Custom のカーブに効きます（Auto は EC の内蔵制御なので対象外）。緊急 100% は実温度で判定します。"] =
            "The fan speed only changes once the temperature has moved by at least this much (up or down), so small sensor jitter does not make the fans hunt. Applies to the Silent / Performance / Custom curves (not Auto, which is the EC's own control). Emergency 100% uses the real temperature.",
        ["カーブには、この秒数の平均温度を使います。負荷の瞬間的な変化で温度が一時的に跳ねても回転数が上下しにくくなり、負荷が続けば平均も上がって回転数が上がります。ヒステリシスは平均した温度に対して効きます。緊急 100% は平均せず実温度で判定します。オフで平均化なし。"] =
            "The curve uses the average temperature over this many seconds. Short spikes from bursts of load barely move the fans, while a sustained load still raises the average and the speed. Hysteresis applies to the averaged temperature. Emergency 100% uses the real temperature. Off = no averaging.",
        ["1 秒ごとに、温度・アプリが要求した回転数（%）・EC から読み返した設定値・実際の回転数を CSV に記録します。ファンが指示どおり動いているかの確認用です。保存先は exe と同じフォルダの logs で、1 日 1 ファイル（約 10 MB）、直近 3 日分だけ残して古いものは自動で削除します。"] =
            "Every second, records the temperatures, the speed (%) the app asked for, the values read back from the EC and the actual RPM to a CSV file, to check that the fans follow. Saved in \"logs\" next to the exe, one file per day (about 10 MB); only the last 3 days are kept.",
        ["制御温度がこの値に達すると、モードに関係なく全ファンを 100% にします。"] = "When the control temperature reaches this value, all fans run at 100% regardless of the mode.",
        ["緊急 100% になった後、制御温度がこの値まで下がるまで 100% を続けます。"] = "After an emergency 100%, the fans stay at 100% until the control temperature falls to this value.",
        ["常駐するウィジェットの形です。標準: 回転計・温度・モードと、このウィンドウの詳細設定。コンパクト: FAN の状態・モードのアイコン・メニューだけの小さなウィジェットで、このウィンドウはメニューの「設定を開く」から開きます。"] =
            "Shape of the resident widget. Standard: gauges, temperature, modes and this window's details. Compact: a small widget with only the fan status, mode icons and a menu; this window opens from the menu's \"Open settings\".",
        ["システム: Windows のアプリモード（ライト / ダーク）に合わせます。ライト / ダーク: 常にその見た目にします。"] = "System: follows the Windows app mode (light / dark). Light / Dark: always use that look.",
        ["ウィンドウ背景の透け具合です。上げるほど後ろのデスクトップが透けて見えます（すりガラス状のぼかしは残ります）。文字やボタンは透けません。"] =
            "How see-through the window background is. Higher values show more of the desktop behind it (the frosted blur stays). Text and buttons stay opaque.",
        ["ウィジェットを他のウィンドウより前面に表示します。"] = "Keeps the widget above other windows.",
        ["Windows にサインインしたとき、管理者権限でトレイに常駐した状態で起動します（タスク スケジューラに登録）。"] =
            "Starts in the tray with administrator rights when you sign in to Windows (registered in Task Scheduler).",
        ["表示言語を切り替えます。日本語 / English。"] = "Switches the display language. Japanese / English.",

        // ---- sensors
        ["基板"] = "Board",
        ["周囲"] = "Ambient",
        ["充電"] = "Charger",
        ["電池"] = "Battery",
        ["取得できているセンサーのうち最も高い温度を、カーブと緊急 100% の判定に使います（おすすめ）。"] =
            "Uses the highest of the readable sensors for the curve and the emergency 100% check (recommended).",
        ["EC レジスタ 0x79。CPU 内蔵のデジタル温度センサー（DTS: Digital Thermal Sensor）の値を EC が入れる枠です。元ツールの画面表記は「CPU Temp」。主に Intel 機向けで、GEEKOM A9 Mega では 0（未接続）です。"] =
            "EC register 0x79. Slot for the CPU's built-in Digital Thermal Sensor, filled in by the EC; the original tool shows it as \"CPU Temp\". Mainly for Intel machines; reads 0 (not connected) on the GEEKOM A9 Mega.",
        ["EC レジスタ 0x72。CPU 付近の基板に置かれた温度センサー（サーミスタ）の枠です。元ツールの画面表記は「board Temp」（基板温度）。GEEKOM A9 Mega では 0（未接続）です。"] =
            "EC register 0x72. Slot for a temperature sensor (thermistor) on the board near the CPU; the original tool shows it as \"board Temp\". Reads 0 (not connected) on the GEEKOM A9 Mega.",
        ["EC レジスタ 0x73。筐体内の周囲温度（Ambient）の枠です。元ツールの画面表記は「Env. Temp」。GEEKOM A9 Mega では 0（未接続）です。"] =
            "EC register 0x73. Slot for the ambient temperature inside the case; the original tool shows it as \"Env. Temp\". Reads 0 (not connected) on the GEEKOM A9 Mega.",
        ["EC レジスタ 0x76。充電回路（チャージャー IC）付近の温度の枠で、主にノート PC 向けです。元ツールの画面表記は「Chg. Temp」。GEEKOM A9 Mega では 0（未接続）です。"] =
            "EC register 0x76. Slot for the temperature near the charger IC, mainly for laptops; the original tool shows it as \"Chg. Temp\". Reads 0 (not connected) on the GEEKOM A9 Mega.",
        ["EC レジスタ 0x77。元ツールでの名前は「PD Temp」（USB-C 給電＝Power Delivery 回路付近の温度センサー枠）。\nただし GEEKOM A9 Mega では、負荷に合わせて数秒で 10 °C 以上動き、高負荷で 70 °C 台後半まで上がるため、実際には CPU（APU）の温度が入っているとみられます。"] =
            "EC register 0x77. The original tool calls it \"PD Temp\" (a slot for a sensor near the USB-C Power Delivery circuit).\nOn the GEEKOM A9 Mega, however, it moves by 10 °C or more within seconds with the load and reaches the high 70s °C under heavy load, so it most likely carries the CPU (APU) temperature.",
        ["EC レジスタ 0x78。バッテリー温度の枠です。バッテリーのない GEEKOM A9 Mega では 0（未接続）です。"] =
            "EC register 0x78. Slot for the battery temperature. Reads 0 (not connected) on the GEEKOM A9 Mega, which has no battery.",
    };
}
