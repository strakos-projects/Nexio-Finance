using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Microsoft.EntityFrameworkCore;
using NexioFinance.Data;
using NexioFinance.Models;

namespace NexioFinance.Views
{
    public partial class AnalysisView : UserControl
    {
        private List<Transaction> _allTransactions = new List<Transaction>();
        private List<Currency> _currencies = new List<Currency>();
        private List<Account> _cachedAccounts = new List<Account>();

        // Moderní ucelená Fintech paleta
        private readonly string[] _colors =
        {
            "#3B82F6", // Blue
            "#EF4444", // Red
            "#10B981", // Emerald
            "#F59E0B", // Amber
            "#8B5CF6", // Violet
            "#EC4899", // Pink
            "#06B6D4", // Cyan
            "#6366F1", // Indigo
            "#F97316", // Orange
            "#14B8A6", // Teal
            "#84CC16", // Lime
            "#F43F5E"  // Rose
        };

        // Stav režimu analýzy (Měsíční vs. Roční + Měsíční průměr)
        private bool _isInitialized = false;
        private bool _isYearlyMode = false;
        private bool _isYearlyAverageMode = false;
        private int _lastSelectedYear = DateTime.Now.Year;
        private int _lastActiveMonthCount = 0;
        private double _lastSavingsSpentRatio = 0.0;

        // Stav drill-down kategorií
        private int? _drillDownCategoryId = null;
        private string? _drillDownCategoryName = null;
        private List<ChartTransactionItem> _lastConvertedData = new List<ChartTransactionItem>();

        // Stav pro interaktivní Crosshair v grafu zůstatku
        private List<BalanceDataPoint> _balancePoints = new List<BalanceDataPoint>();
        private Line? _hoverVerticalLine;
        private Ellipse? _hoverOuterMarker;
        private Ellipse? _hoverInnerMarker;
        private Border? _hoverTooltipCard;
        private TextBlock? _hoverDateText;
        private TextBlock? _hoverAmountText;
        private TextBlock? _hoverDeltaText;

        public AnalysisView()
        {
            InitializeComponent();
            LoadInitialData();
            InitBalanceFilters();
            _isInitialized = true;
            UpdateHeaderControlsForMode();
            UpdateDashboard();
        }

        private static string Res(string? value, string fallback)
        {
            return string.IsNullOrWhiteSpace(value) ? fallback : value;
        }

        private void LoadInitialData()
        {
            using (var context = new AppDbContext())
            {
                _allTransactions = context.Transactions
                    .Include(t => t.Account)
                    .Include(t => t.Category)
                    .ThenInclude(c => c.ParentCategory)
                    .ToList();

                _currencies = context.Currencies.ToList();
                _cachedAccounts = context.Accounts.ToList();

                CurrencyComboBox.SelectionChanged -= Filter_SelectionChanged;
                CurrencyComboBox.ItemsSource = _currencies;
                var mainCurr = _currencies.FirstOrDefault(c => c.IsMainCurrency) ?? _currencies.FirstOrDefault();
                if (mainCurr != null) CurrencyComboBox.SelectedValue = mainCurr.Code;
                CurrencyComboBox.SelectionChanged += Filter_SelectionChanged;

                var years = _allTransactions.Select(t => t.Date.Year).Distinct().OrderByDescending(y => y).ToList();
                if (!years.Contains(DateTime.Now.Year)) years.Insert(0, DateTime.Now.Year);
                years = years.Distinct().OrderByDescending(y => y).ToList();

                YearComboBox.SelectionChanged -= Filter_SelectionChanged;
                YearComboBox.ItemsSource = years;
                if (years.Count > 0) YearComboBox.SelectedIndex = 0;
                YearComboBox.SelectionChanged += Filter_SelectionChanged;

                var months = Enumerable.Range(1, 12)
                    .Select(m => new MonthOption
                    {
                        Number = m,
                        Name = GetCapitalizedMonthName(m)
                    })
                    .ToList();

                MonthComboBox.SelectionChanged -= Filter_SelectionChanged;
                MonthComboBox.ItemsSource = months;

                // Předvybereme nejnovější měsíc s daty v daném roce, případně aktuální měsíc
                int selectedYear = YearComboBox.SelectedItem is int y ? y : DateTime.Now.Year;
                var latestTxInYear = _allTransactions
                    .Where(t => t.Date.Year == selectedYear)
                    .OrderByDescending(t => t.Date)
                    .FirstOrDefault();
                MonthComboBox.SelectedValue = latestTxInYear != null ? latestTxInYear.Date.Month : DateTime.Now.Month;
                MonthComboBox.SelectionChanged += Filter_SelectionChanged;
            }
        }

        private void InitBalanceFilters()
        {
            BalanceAccountFilter.SelectionChanged -= BalanceFilter_SelectionChanged;
            BalanceRangeFilter.SelectionChanged -= BalanceFilter_SelectionChanged;
            BalanceGranularityFilter.SelectionChanged -= BalanceFilter_SelectionChanged;

            BalanceAccountFilter.Items.Clear();
            BalanceAccountFilter.Items.Add(Res(Nexio_Finance.Properties.Resources.FilterAllAccounts, "Všechny účty"));
            foreach (var acc in _cachedAccounts) BalanceAccountFilter.Items.Add(acc.Name);
            BalanceAccountFilter.SelectedIndex = 0;

            BalanceRangeFilter.Items.Clear();
            BalanceRangeFilter.Items.Add(Res(Nexio_Finance.Properties.Resources.FilterLast30Days, "Posledních 30 dní"));
            BalanceRangeFilter.Items.Add(Res(Nexio_Finance.Properties.Resources.FilterSelectedYear, "Vybraný rok"));
            BalanceRangeFilter.Items.Add(Res(Nexio_Finance.Properties.Resources.FilterAllTime, "Celé období"));
            BalanceRangeFilter.SelectedIndex = 0;

            BalanceGranularityFilter.Items.Clear();
            BalanceGranularityFilter.Items.Add(Res(Nexio_Finance.Properties.Resources.FilterByDays, "Po dnech"));
            BalanceGranularityFilter.Items.Add(Res(Nexio_Finance.Properties.Resources.FilterByWeeks, "Po týdnech"));
            BalanceGranularityFilter.Items.Add(Res(Nexio_Finance.Properties.Resources.FilterByMonths, "Po měsících"));
            BalanceGranularityFilter.SelectedIndex = 0;

            BalanceAccountFilter.SelectionChanged += BalanceFilter_SelectionChanged;
            BalanceRangeFilter.SelectionChanged += BalanceFilter_SelectionChanged;
            BalanceGranularityFilter.SelectionChanged += BalanceFilter_SelectionChanged;
        }

        private static string GetCapitalizedMonthName(int month)
        {
            string name = CultureInfo.CurrentUICulture.DateTimeFormat.GetMonthName(month);
            return string.IsNullOrEmpty(name) ? month.ToString() : char.ToUpper(name[0]) + name.Substring(1);
        }

        private static string GetCapitalizedShortMonthName(int month)
        {
            string name = CultureInfo.CurrentUICulture.DateTimeFormat.GetAbbreviatedMonthName(month).TrimEnd('.');
            return string.IsNullOrEmpty(name) ? month.ToString("00") : char.ToUpper(name[0]) + name.Substring(1);
        }

        private int GetSelectedMonth()
        {
            if (MonthComboBox.SelectedValue is int m) return m;
            if (MonthComboBox.SelectedItem is MonthOption opt) return opt.Number;
            return DateTime.Now.Month;
        }

        private void UpdateHeaderControlsForMode()
        {
            MonthComboBox.Visibility = _isYearlyMode ? Visibility.Collapsed : Visibility.Visible;
            YearlyAvgToggleButton.Visibility = _isYearlyMode ? Visibility.Visible : Visibility.Collapsed;

            PrevPeriodButton.ToolTip = _isYearlyMode
                ? Res(Nexio_Finance.Properties.Resources.AnalysisPrevYearTooltip, "Předchozí rok")
                : Res(Nexio_Finance.Properties.Resources.AnalysisPrevMonthTooltip, "Předchozí měsíc");
            NextPeriodButton.ToolTip = _isYearlyMode
                ? Res(Nexio_Finance.Properties.Resources.AnalysisNextYearTooltip, "Další rok")
                : Res(Nexio_Finance.Properties.Resources.AnalysisNextMonthTooltip, "Další měsíc");
        }

        private void UserControl_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!IsLoaded) return;
            UpdateSavingsProgressBarWidth();
            DrawBarChart(_lastConvertedData);
            if (CurrencyComboBox.SelectedItem is Currency targetCurrency)
            {
                decimal targetRate = targetCurrency.ExchangeRate != 0 ? targetCurrency.ExchangeRate : 1m;
                DrawIncomeTrendChart(targetCurrency, targetRate);
            }
            UpdateBalanceChart();
        }

        private void SavingsProgressTrack_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateSavingsProgressBarWidth();
        }

        private void UpdateSavingsProgressBarWidth()
        {
            if (SavingsProgressTrack == null || SavingsProgressBar == null) return;
            double trackWidth = SavingsProgressTrack.ActualWidth;
            if (trackWidth <= 0) return;
            SavingsProgressBar.Width = Math.Clamp(trackWidth * _lastSavingsSpentRatio, 0, trackWidth);
        }

        private void BalanceTrendCanvas_Loaded(object sender, RoutedEventArgs e)
        {
            UpdateSavingsProgressBarWidth();
            DrawBarChart(_lastConvertedData);
            if (CurrencyComboBox.SelectedItem is Currency targetCurrency)
            {
                decimal targetRate = targetCurrency.ExchangeRate != 0 ? targetCurrency.ExchangeRate : 1m;
                DrawIncomeTrendChart(targetCurrency, targetRate);
            }
            UpdateBalanceChart();
        }

        private void PeriodMode_Changed(object sender, RoutedEventArgs e)
        {
            if (!_isInitialized) return;

            bool newYearlyMode = ModeYearlyRadio.IsChecked == true;
            if (newYearlyMode == _isYearlyMode) return;

            _isYearlyMode = newYearlyMode;
            UpdateHeaderControlsForMode();

            _drillDownCategoryId = null;
            _drillDownCategoryName = null;
            BackButton.Visibility = Visibility.Collapsed;
            DrillDownHintBadge.Visibility = Visibility.Visible;

            // Jemná synchronizace grafu zůstatku při vstupu do Ročního režimu
            if (_isYearlyMode)
            {
                BalanceRangeFilter.SelectionChanged -= BalanceFilter_SelectionChanged;
                BalanceGranularityFilter.SelectionChanged -= BalanceFilter_SelectionChanged;
                BalanceRangeFilter.SelectedIndex = 1; // Vybraný rok
                BalanceGranularityFilter.SelectedIndex = 1; // Po týdnech
                BalanceRangeFilter.SelectionChanged += BalanceFilter_SelectionChanged;
                BalanceGranularityFilter.SelectionChanged += BalanceFilter_SelectionChanged;
            }

            UpdateDashboard();
            UpdateBalanceChart();
        }

        private void YearlyAvgToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (!_isInitialized) return;
            _isYearlyAverageMode = YearlyAvgToggleButton.IsChecked == true;
            // Zachováváme případný otevřený drill-down kategorií
            UpdateDashboard();
        }

        private void PrevPeriodButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isYearlyMode)
                ShiftSelectedYear(-1);
            else
                ShiftSelectedMonth(-1);
        }

        private void NextPeriodButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isYearlyMode)
                ShiftSelectedYear(1);
            else
                ShiftSelectedMonth(1);
        }

        private void ShiftSelectedYear(int yearDelta)
        {
            if (YearComboBox.SelectedItem == null) return;
            int newYear = (int)YearComboBox.SelectedItem + yearDelta;
            EnsureYearInComboBox(newYear);

            YearComboBox.SelectionChanged -= Filter_SelectionChanged;
            YearComboBox.SelectedItem = newYear;
            YearComboBox.SelectionChanged += Filter_SelectionChanged;

            Filter_SelectionChanged(this, null!);
        }

        private void ShiftSelectedMonth(int monthDelta)
        {
            if (YearComboBox.SelectedItem == null) return;
            int year = (int)YearComboBox.SelectedItem;
            int month = GetSelectedMonth();

            DateTime dt = new DateTime(year, month, 1).AddMonths(monthDelta);
            EnsureYearInComboBox(dt.Year);

            YearComboBox.SelectionChanged -= Filter_SelectionChanged;
            MonthComboBox.SelectionChanged -= Filter_SelectionChanged;

            YearComboBox.SelectedItem = dt.Year;
            MonthComboBox.SelectedValue = dt.Month;

            YearComboBox.SelectionChanged += Filter_SelectionChanged;
            MonthComboBox.SelectionChanged += Filter_SelectionChanged;

            Filter_SelectionChanged(this, null!);
        }

        private void EnsureYearInComboBox(int year)
        {
            if (YearComboBox.ItemsSource is List<int> years && !years.Contains(year))
            {
                years.Add(year);
                years.Sort((a, b) => b.CompareTo(a));
                YearComboBox.ItemsSource = null;
                YearComboBox.ItemsSource = years;
            }
        }

        private void Filter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isInitialized) return;
            _drillDownCategoryId = null;
            _drillDownCategoryName = null;
            BackButton.Visibility = Visibility.Collapsed;
            DrillDownHintBadge.Visibility = Visibility.Visible;
            UpdateDashboard();
            UpdateBalanceChart();
        }

        private void BalanceFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isInitialized) return;
            UpdateBalanceChart();
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            _drillDownCategoryId = null;
            _drillDownCategoryName = null;
            BackButton.Visibility = Visibility.Collapsed;
            DrillDownHintBadge.Visibility = Visibility.Visible;
            UpdateBarChartHeader();
            DrawBarChart(_lastConvertedData);
        }

        private decimal ConvertAmount(Transaction t, decimal targetRate)
        {
            var accCurrency = _currencies.FirstOrDefault(c => c.Code == t.Account?.Currency);
            decimal rateToMain = (accCurrency != null && accCurrency.ExchangeRate != 0) ? accCurrency.ExchangeRate : 1m;
            return (t.Amount * rateToMain) / targetRate;
        }

        private string FormatYearlySubtitle(int selectedYear, int activeMonthCount, bool showAvg)
        {
            if (activeMonthCount <= 0)
            {
                return string.Format(
                    Res(Nexio_Finance.Properties.Resources.AnalysisSubtitleYearlyEmpty, "Roční souhrn • žádná data v roce {0}"),
                    selectedYear);
            }

            if (activeMonthCount == 12)
            {
                return showAvg
                    ? Res(Nexio_Finance.Properties.Resources.AnalysisSubtitleYearlyAvgFull, "Zobrazen měsíční průměr • z 12 měsíců")
                    : Res(Nexio_Finance.Properties.Resources.AnalysisSubtitleYearlyFull, "Roční souhrn • průměr z 12 měsíců");
            }

            if (activeMonthCount == 1)
            {
                return showAvg
                    ? Res(Nexio_Finance.Properties.Resources.AnalysisSubtitleYearlyAvgActive1, "Zobrazen měsíční průměr • z 1 aktivního měsíce")
                    : Res(Nexio_Finance.Properties.Resources.AnalysisSubtitleYearlyActive1, "Roční souhrn • průměr z 1 aktivního měsíce");
            }

            if (activeMonthCount >= 2 && activeMonthCount <= 4)
            {
                string tpl = showAvg
                    ? Res(Nexio_Finance.Properties.Resources.AnalysisSubtitleYearlyAvgActiveFew, "Zobrazen měsíční průměr • ze {0} aktivních měsíců")
                    : Res(Nexio_Finance.Properties.Resources.AnalysisSubtitleYearlyActiveFew, "Roční souhrn • průměr ze {0} aktivních měsíců");
                return string.Format(tpl, activeMonthCount);
            }

            string tplMany = showAvg
                ? Res(Nexio_Finance.Properties.Resources.AnalysisSubtitleYearlyAvgActiveMany, "Zobrazen měsíční průměr • z {0} aktivních měsíců")
                : Res(Nexio_Finance.Properties.Resources.AnalysisSubtitleYearlyActiveMany, "Roční souhrn • průměr z {0} aktivních měsíců");
            return string.Format(tplMany, activeMonthCount);
        }

        private string BuildAverageFormulaTooltip(int activeMonthCount)
        {
            if (activeMonthCount <= 0) return string.Empty;
            if (activeMonthCount == 12) return "Měsíční průměr = roční součet ÷ 12 měsíců.";
            if (activeMonthCount == 1) return "Měsíční průměr = roční součet ÷ 1 aktivní měsíc.";
            if (activeMonthCount <= 4) return $"Měsíční průměr = roční součet ÷ {activeMonthCount} aktivní měsíce.";
            return $"Měsíční průměr = roční součet ÷ {activeMonthCount} aktivních měsíců.";
        }

        private void UpdateBarChartHeader()
        {
            bool showAvg = _isYearlyMode && _isYearlyAverageMode && _lastActiveMonthCount > 0;

            if (_drillDownCategoryId != null && !string.IsNullOrEmpty(_drillDownCategoryName))
            {
                if (showAvg)
                {
                    BarChartTitle.Text = string.Format(
                        Res(Nexio_Finance.Properties.Resources.AnalysisDrillDownSubAvg, "Ø měsíční podkategorie: {0}"),
                        _drillDownCategoryName);
                }
                else if (_isYearlyMode)
                {
                    BarChartTitle.Text = string.Format(
                        Res(Nexio_Finance.Properties.Resources.AnalysisDrillDownSubYearly, "Roční podkategorie: {0}"),
                        _drillDownCategoryName);
                }
                else
                {
                    BarChartTitle.Text = string.Format(
                        Res(Nexio_Finance.Properties.Resources.AnalysisDrillDownSubMonthly, "Detail podkategorií: {0}"),
                        _drillDownCategoryName);
                }
            }
            else
            {
                if (showAvg)
                {
                    BarChartTitle.Text = Res(Nexio_Finance.Properties.Resources.AnalysisExpenseDetailAvg, "Průměrné měsíční výdaje dle kategorií");
                }
                else if (_isYearlyMode)
                {
                    BarChartTitle.Text = Res(Nexio_Finance.Properties.Resources.AnalysisExpenseDetailYearly, "Roční výdaje dle hlavních kategorií");
                }
                else
                {
                    BarChartTitle.Text = Res(Nexio_Finance.Properties.Resources.AnalysisExpenseDetail, "Detail výdajů dle hlavních kategorií");
                }
            }
        }

        private void UpdateDashboard()
        {
            if (YearComboBox.SelectedItem == null || CurrencyComboBox.SelectedItem == null) return;
            if (!_isYearlyMode && MonthComboBox.SelectedItem == null) return;

            int selectedYear = (int)YearComboBox.SelectedItem;
            int selectedMonth = GetSelectedMonth();
            _lastSelectedYear = selectedYear;

            var targetCurrency = CurrencyComboBox.SelectedItem as Currency;
            if (targetCurrency == null) return;
            decimal targetRate = targetCurrency.ExchangeRate != 0 ? targetCurrency.ExchangeRate : 1m;

            // Filtrování transakcí dle zvoleného režimu (Měsíc vs. Rok)
            List<Transaction> filtered;
            if (_isYearlyMode)
            {
                filtered = _allTransactions
                    .Where(t => t.Type != TransactionType.Transfer && t.Date.Year == selectedYear)
                    .ToList();
            }
            else
            {
                filtered = _allTransactions
                    .Where(t => t.Type != TransactionType.Transfer && t.Date.Year == selectedYear && t.Date.Month == selectedMonth)
                    .ToList();
            }

            var activeMonths = filtered.Select(t => t.Date.Month).Distinct().ToList();
            int activeMonthCount = _isYearlyMode ? activeMonths.Count : 1;
            _lastActiveMonthCount = activeMonthCount;

            // Ošetření prázdného roku pro přepínač Ø / měsíc
            if (_isYearlyMode)
            {
                if (activeMonthCount == 0)
                {
                    YearlyAvgToggleButton.Checked -= YearlyAvgToggle_Changed;
                    YearlyAvgToggleButton.Unchecked -= YearlyAvgToggle_Changed;
                    YearlyAvgToggleButton.IsChecked = false;
                    _isYearlyAverageMode = false;
                    YearlyAvgToggleButton.IsEnabled = false;
                    YearlyAvgToggleButton.ToolTip = Res(Nexio_Finance.Properties.Resources.AnalysisNoDataYear, "Žádná data ve vybraném roce");
                    YearlyAvgToggleButton.Checked += YearlyAvgToggle_Changed;
                    YearlyAvgToggleButton.Unchecked += YearlyAvgToggle_Changed;
                }
                else
                {
                    YearlyAvgToggleButton.IsEnabled = true;
                    string baseHint = _isYearlyAverageMode
                        ? Res(Nexio_Finance.Properties.Resources.AnalysisAvgToggleTooltipOn, "Zobrazen měsíční průměr — kliknutím vrátíte roční souhrn")
                        : Res(Nexio_Finance.Properties.Resources.AnalysisAvgToggleTooltipOff, "Přepnout hodnoty na měsíční průměr");
                    YearlyAvgToggleButton.ToolTip = $"{baseHint}\n{BuildAverageFormulaTooltip(activeMonthCount)}";
                }
            }

            bool showAvgPrimary = _isYearlyMode && _isYearlyAverageMode && activeMonthCount > 0;

            // Aktualizace titulku a podtitulku hlavičky
            if (_isYearlyMode)
            {
                ActivePeriodTitle.Text = string.Format(
                    Res(Nexio_Finance.Properties.Resources.AnalysisTitleYearly, "Finanční analýza — Rok {0}"),
                    selectedYear);
                ActivePeriodSubtitle.Text = FormatYearlySubtitle(selectedYear, activeMonthCount, showAvgPrimary);
                ActivePeriodSubtitle.Foreground = BrushFromHex(showAvgPrimary ? "#2563EB" : "#64748B");
                ActivePeriodSubtitle.FontWeight = showAvgPrimary ? FontWeights.Medium : FontWeights.Normal;
            }
            else
            {
                string monthName = GetCapitalizedMonthName(selectedMonth);
                ActivePeriodTitle.Text = string.Format(
                    Res(Nexio_Finance.Properties.Resources.AnalysisTitleMonthly, "Finanční analýza — {0} {1}"),
                    monthName, selectedYear);
                ActivePeriodSubtitle.Text = Res(Nexio_Finance.Properties.Resources.AnalysisSubtitleMonthly, "Přehled cashflow, kategorií a vývoje majetku");
                ActivePeriodSubtitle.Foreground = BrushFromHex("#64748B");
                ActivePeriodSubtitle.FontWeight = FontWeights.Normal;
            }

            // Přepočet transakcí do cílové měny
            var convertedData = new List<ChartTransactionItem>(filtered.Count);
            foreach (var t in filtered)
            {
                convertedData.Add(new ChartTransactionItem
                {
                    Category = t.Category,
                    Type = t.Type,
                    ConvertedAmount = ConvertAmount(t, targetRate)
                });
            }
            _lastConvertedData = convertedData;

            decimal totalInc = convertedData.Where(t => t.Type == TransactionType.Income).Sum(t => t.ConvertedAmount);
            decimal totalExp = Math.Abs(convertedData.Where(t => t.Type == TransactionType.Expense).Sum(t => t.ConvertedAmount));
            decimal netSavings = totalInc - totalExp;

            decimal avgInc = activeMonthCount > 0 ? totalInc / activeMonthCount : 0m;
            decimal avgExp = activeMonthCount > 0 ? totalExp / activeMonthCount : 0m;
            decimal avgNet = activeMonthCount > 0 ? netSavings / activeMonthCount : 0m;

            decimal dispInc = showAvgPrimary ? avgInc : totalInc;
            decimal dispExp = showAvgPrimary ? avgExp : totalExp;
            decimal dispNet = showAvgPrimary ? avgNet : netSavings;

            // Hlavní KPI hodnoty + volitelný sufix "/ měs."
            TotalIncomeText.Text = $"{dispInc:N2} {targetCurrency.Code}";
            TotalExpenseText.Text = $"{dispExp:N2} {targetCurrency.Code}";
            SavingsText.Text = $"{(dispNet >= 0 ? "+" : "")}{dispNet:N2} {targetCurrency.Code}";
            SavingsText.Foreground = BrushFromHex(dispNet >= 0 ? "#2563EB" : "#DC2626");

            Visibility suffixVis = showAvgPrimary ? Visibility.Visible : Visibility.Collapsed;
            IncomeValueSuffix.Visibility = suffixVis;
            ExpenseValueSuffix.Visibility = suffixVis;
            SavingsValueSuffix.Visibility = suffixVis;

            // Sekundární proužky na všech 3 KPI kartách (jen v Ročním režimu)
            if (_isYearlyMode)
            {
                IncomeSecondaryRow.Visibility = Visibility.Visible;
                ExpenseSecondaryRow.Visibility = Visibility.Visible;
                SavingsSecondaryRow.Visibility = Visibility.Visible;

                string formulaTooltip = activeMonthCount > 0
                    ? BuildAverageFormulaTooltip(activeMonthCount)
                    : Res(Nexio_Finance.Properties.Resources.AnalysisNoDataYear, "Žádná data ve vybraném roce");

                IncomeSecondaryRow.ToolTip = formulaTooltip;
                ExpenseSecondaryRow.ToolTip = formulaTooltip;
                SavingsSecondaryRow.ToolTip = formulaTooltip;

                if (showAvgPrimary)
                {
                    string yearTotalLbl = string.Format(
                        Res(Nexio_Finance.Properties.Resources.AnalysisYearTotalLabel, "Celkem za {0}"),
                        selectedYear);
                    IncomeSecondaryLabel.Text = yearTotalLbl;
                    ExpenseSecondaryLabel.Text = yearTotalLbl;
                    SavingsSecondaryLabel.Text = yearTotalLbl;

                    IncomeSecondaryValue.Text = $"{totalInc:N0} {targetCurrency.Code}";
                    IncomeSecondaryValue.Foreground = BrushFromHex("#0F172A");

                    ExpenseSecondaryValue.Text = $"{totalExp:N0} {targetCurrency.Code}";
                    ExpenseSecondaryValue.Foreground = BrushFromHex("#0F172A");

                    SavingsSecondaryValue.Text = $"{(netSavings >= 0 ? "+" : "")}{netSavings:N0} {targetCurrency.Code}";
                    SavingsSecondaryValue.Foreground = BrushFromHex(netSavings >= 0 ? "#2563EB" : "#DC2626");
                }
                else
                {
                    string avgLbl = Res(Nexio_Finance.Properties.Resources.AnalysisAvgPerMonthShort, "Ø / měsíc");
                    IncomeSecondaryLabel.Text = avgLbl;
                    ExpenseSecondaryLabel.Text = avgLbl;
                    SavingsSecondaryLabel.Text = avgLbl;

                    IncomeSecondaryValue.Text = $"{avgInc:N0} {targetCurrency.Code}";
                    IncomeSecondaryValue.Foreground = BrushFromHex("#059669");

                    ExpenseSecondaryValue.Text = $"{avgExp:N0} {targetCurrency.Code}";
                    ExpenseSecondaryValue.Foreground = BrushFromHex("#DC2626");

                    SavingsSecondaryValue.Text = $"{(avgNet >= 0 ? "+" : "")}{avgNet:N0} {targetCurrency.Code}";
                    SavingsSecondaryValue.Foreground = BrushFromHex(avgNet >= 0 ? "#2563EB" : "#DC2626");
                }
            }
            else
            {
                IncomeSecondaryRow.Visibility = Visibility.Collapsed;
                ExpenseSecondaryRow.Visibility = Visibility.Collapsed;
                SavingsSecondaryRow.Visibility = Visibility.Collapsed;
            }

            // Spodní subtexty KPI karet
            int incCount = convertedData.Count(t => t.Type == TransactionType.Income);
            int expCount = convertedData.Count(t => t.Type == TransactionType.Expense);

            int daysForDailyAvg;
            if (_isYearlyMode)
            {
                daysForDailyAvg = activeMonthCount == 12
                    ? (DateTime.IsLeapYear(selectedYear) ? 366 : 365)
                    : activeMonths.Sum(m => DateTime.DaysInMonth(selectedYear, m));
            }
            else
            {
                daysForDailyAvg = DateTime.DaysInMonth(selectedYear, selectedMonth);
            }

            decimal avgDailyExpense = daysForDailyAvg > 0 ? totalExp / daysForDailyAvg : 0m;
            IncomeSubText.Text = _isYearlyMode
                ? $"{incCount} příjmových transakcí za rok {selectedYear}"
                : $"{incCount} příjmových transakcí v období";
            ExpenseSubText.Text = $"{expCount} výdajů • Ø {avgDailyExpense:N0} {targetCurrency.Code} / den";

            // Srovnávací trend badges (MoM v Měsíčním režimu / YoY v Ročním režimu)
            if (_isYearlyMode)
            {
                int prevYear = selectedYear - 1;
                var prevYearTxs = _allTransactions
                    .Where(t => t.Type != TransactionType.Transfer && t.Date.Year == prevYear)
                    .ToList();
                int prevActiveMonths = prevYearTxs.Select(t => t.Date.Month).Distinct().Count();
                decimal prevYearInc = prevYearTxs.Where(t => t.Type == TransactionType.Income).Sum(t => ConvertAmount(t, targetRate));
                decimal prevYearExp = Math.Abs(prevYearTxs.Where(t => t.Type == TransactionType.Expense).Sum(t => ConvertAmount(t, targetRate)));

                // Pojistka proti zkreslení neúplného roku: při < 12 měsících nebo v Ø režimu srovnáváme měsíční průměry
                bool compareByMonthlyAvg = showAvgPrimary || activeMonthCount < 12 || prevActiveMonths < 12;

                decimal curIncCmp = compareByMonthlyAvg ? avgInc : totalInc;
                decimal prevIncCmp = (compareByMonthlyAvg && prevActiveMonths > 0) ? prevYearInc / prevActiveMonths : prevYearInc;

                decimal curExpCmp = compareByMonthlyAvg ? avgExp : totalExp;
                decimal prevExpCmp = (compareByMonthlyAvg && prevActiveMonths > 0) ? prevYearExp / prevActiveMonths : prevYearExp;

                string vsYearLbl = string.Format(Res(Nexio_Finance.Properties.Resources.AnalysisVsPrevYear, "vs {0}"), prevYear);
                string noPrevYearLbl = string.Format(Res(Nexio_Finance.Properties.Resources.AnalysisNoPrevYearData, "Bez dat {0}"), prevYear);

                UpdateYearlyTrendBadge(
                    IncomeTrendBadge, IncomeTrendBadgeText,
                    curIncCmp, prevIncCmp, activeMonthCount, prevActiveMonths,
                    selectedYear, prevYear, targetCurrency.Code, compareByMonthlyAvg,
                    vsYearLbl, noPrevYearLbl, invertColors: false);

                UpdateYearlyTrendBadge(
                    ExpenseTrendBadge, ExpenseTrendBadgeText,
                    curExpCmp, prevExpCmp, activeMonthCount, prevActiveMonths,
                    selectedYear, prevYear, targetCurrency.Code, compareByMonthlyAvg,
                    vsYearLbl, noPrevYearLbl, invertColors: true);
            }
            else
            {
                DateTime periodDate = new DateTime(selectedYear, selectedMonth, 1);
                DateTime prevDate = periodDate.AddMonths(-1);
                var prevFiltered = _allTransactions
                    .Where(t => t.Type != TransactionType.Transfer && t.Date.Year == prevDate.Year && t.Date.Month == prevDate.Month)
                    .ToList();

                decimal prevInc = prevFiltered.Where(t => t.Type == TransactionType.Income).Sum(t => ConvertAmount(t, targetRate));
                decimal prevExp = Math.Abs(prevFiltered.Where(t => t.Type == TransactionType.Expense).Sum(t => ConvertAmount(t, targetRate)));

                string vsPrevMonth = Res(Nexio_Finance.Properties.Resources.AnalysisVsPrevMonth, "vs min. m.");
                UpdateMomBadge(IncomeTrendBadge, IncomeTrendBadgeText, totalInc, prevInc, vsPrevMonth, invertColors: false);
                UpdateMomBadge(ExpenseTrendBadge, ExpenseTrendBadgeText, totalExp, prevExp, vsPrevMonth, invertColors: true);
            }

            // Míra úspor a responzivní progress bar
            if (totalInc > 0)
            {
                decimal savingsRate = (netSavings / totalInc) * 100m;
                decimal spentRatio = Math.Clamp(totalExp / totalInc, 0m, 1m);

                SavingsRateBadgeText.Text = $"Úspora: {savingsRate:N1} %";
                SavingsRateBadge.Background = BrushFromHex(savingsRate >= 0 ? "#EFF6FF" : "#FEF2F2");
                SavingsRateBadgeText.Foreground = BrushFromHex(savingsRate >= 0 ? "#2563EB" : "#DC2626");

                _lastSavingsSpentRatio = (double)spentRatio;
                SavingsProgressBar.Background = BrushFromHex(totalExp <= totalInc ? "#3B82F6" : "#EF4444");
                SavingsRatioSubText.Text = $"{(totalExp / totalInc) * 100m:N0} % příjmů utraceno";
            }
            else
            {
                SavingsRateBadgeText.Text = totalExp > 0 ? "Bez příjmů" : "0 %";
                SavingsRateBadge.Background = BrushFromHex("#F1F5F9");
                SavingsRateBadgeText.Foreground = BrushFromHex("#64748B");

                _lastSavingsSpentRatio = totalExp > 0 ? 1.0 : 0.0;
                SavingsProgressBar.Background = BrushFromHex("#EF4444");
                SavingsRatioSubText.Text = totalExp > 0 ? "100 % čerpání z rezerv" : "Žádná aktivita";
            }
            UpdateSavingsProgressBarWidth();

            // Vykreslení grafů a sekcí
            UpdateBarChartHeader();
            DrawIncomePieChart(convertedData, targetCurrency.Code);
            DrawExpensePieChart(convertedData, targetCurrency.Code);
            DrawBarChart(convertedData);
            DrawIncomeTrendChart(targetCurrency, targetRate);
        }

        private void UpdateMomBadge(Border badge, TextBlock textBlock, decimal current, decimal previous, string vsLabel, bool invertColors)
        {
            if (previous <= 0)
            {
                badge.Background = BrushFromHex("#F1F5F9");
                textBlock.Foreground = BrushFromHex("#64748B");
                textBlock.Text = "Nové období";
                badge.ToolTip = null;
                return;
            }

            decimal diffPct = ((current - previous) / previous) * 100m;
            string sign = diffPct >= 0 ? "▲ +" : "▼ ";
            textBlock.Text = $"{sign}{diffPct:N1} % {vsLabel}";
            badge.ToolTip = null;

            bool isPositiveOutcome = invertColors ? diffPct <= 0 : diffPct >= 0;
            badge.Background = BrushFromHex(isPositiveOutcome ? "#ECFDF5" : "#FEF2F2");
            textBlock.Foreground = BrushFromHex(isPositiveOutcome ? "#059669" : "#DC2626");
        }

        private void UpdateYearlyTrendBadge(
            Border badge, TextBlock textBlock,
            decimal currentCmp, decimal previousCmp,
            int curActiveMonths, int prevActiveMonths,
            int selectedYear, int prevYear, string currencyCode,
            bool comparedByMonthlyAvg,
            string vsYearLabel, string noPrevYearLabel, bool invertColors)
        {
            if (curActiveMonths == 0 || prevActiveMonths == 0 || previousCmp <= 0)
            {
                badge.Background = BrushFromHex("#F1F5F9");
                textBlock.Foreground = BrushFromHex("#64748B");
                textBlock.Text = curActiveMonths == 0 ? "Bez dat" : noPrevYearLabel;
                badge.ToolTip = curActiveMonths == 0
                    ? Res(Nexio_Finance.Properties.Resources.AnalysisNoDataYear, "Žádná data ve vybraném roce")
                    : $"V roce {prevYear} nejsou srovnatelná data.";
                return;
            }

            decimal diffPct = ((currentCmp - previousCmp) / previousCmp) * 100m;
            string sign = diffPct >= 0 ? "▲ +" : "▼ ";
            textBlock.Text = $"{sign}{diffPct:N1} % {vsYearLabel}";

            badge.ToolTip = comparedByMonthlyAvg
                ? $"Férové srovnání měsíčních průměrů:\n{selectedYear}: Ø {currentCmp:N0} {currencyCode}/měs. (z {curActiveMonths} měs.)\n{prevYear}: Ø {previousCmp:N0} {currencyCode}/měs. (z {prevActiveMonths} měs.)"
                : $"Srovnání ročních souhrnů:\n{selectedYear}: {currentCmp:N0} {currencyCode}\n{prevYear}: {previousCmp:N0} {currencyCode}";

            bool isPositiveOutcome = invertColors ? diffPct <= 0 : diffPct >= 0;
            badge.Background = BrushFromHex(isPositiveOutcome ? "#ECFDF5" : "#FEF2F2");
            textBlock.Foreground = BrushFromHex(isPositiveOutcome ? "#059669" : "#DC2626");
        }

        // ==========================================
        // PRSTENCOVÉ (DONUT) GRAFY S BOHATOU LEGENDOU
        // ==========================================
        private void DrawIncomePieChart(List<ChartTransactionItem> data, string currencyCode)
        {
            bool showAvg = _isYearlyMode && _isYearlyAverageMode && _lastActiveMonthCount > 0;
            IncomeDonutBadgeText.Text = showAvg
                ? Res(Nexio_Finance.Properties.Resources.AnalysisDonutIncomeAvgBadge, "Ø PŘÍJMY / MĚS.")
                : Res(Nexio_Finance.Properties.Resources.AnalysisDonutIncomeBadge, "PŘÍJMY");

            if (showAvg)
                IncomeDonutSubtitleText.Text = Res(Nexio_Finance.Properties.Resources.AnalysisIncomeDonutSubAvg, "Průměrné měsíční příjmy podle kategorií");
            else if (_isYearlyMode)
                IncomeDonutSubtitleText.Text = Res(Nexio_Finance.Properties.Resources.AnalysisIncomeDonutSubYearly, "Roční rozložení příjmů podle kategorií");
            else
                IncomeDonutSubtitleText.Text = Res(Nexio_Finance.Properties.Resources.AnalysisIncomeDonutSubMonthly, "Rozložení příjmů podle hlavních kategorií");

            var grouped = data.Where(t => t.Type == TransactionType.Income && t.Category != null)
                .GroupBy(t => t.Category!.ParentCategory ?? t.Category!)
                .Select(g =>
                {
                    decimal sum = g.Sum(t => t.ConvertedAmount);
                    return new CategoryChartItem
                    {
                        Id = g.Key.Id,
                        Name = g.Key.Name,
                        Amount = sum,
                        MonthlyAverage = _lastActiveMonthCount > 0 ? sum / _lastActiveMonthCount : 0m,
                        Count = g.Count()
                    };
                })
                .Where(x => x.Amount > 0)
                .OrderByDescending(x => x.Amount)
                .ToList();

            decimal total = grouped.Sum(x => x.Amount);
            decimal totalAvg = _lastActiveMonthCount > 0 ? total / _lastActiveMonthCount : 0m;

            SetDonutCenterDefault(isExpenseChart: false, total, totalAvg, grouped.Count, currencyCode);
            DrawDonut(IncomePieCanvas, IncomeLegend, grouped, total, totalAvg, currencyCode, isExpenseChart: false);
        }

        private void DrawExpensePieChart(List<ChartTransactionItem> data, string currencyCode)
        {
            bool showAvg = _isYearlyMode && _isYearlyAverageMode && _lastActiveMonthCount > 0;
            ExpenseDonutBadgeText.Text = showAvg
                ? Res(Nexio_Finance.Properties.Resources.AnalysisDonutExpenseAvgBadge, "Ø NÁKLADY / MĚS.")
                : Res(Nexio_Finance.Properties.Resources.AnalysisDonutExpenseBadge, "NÁKLADY");

            ExpenseDonutSubtitleText.Text = showAvg
                ? Res(Nexio_Finance.Properties.Resources.AnalysisExpenseDonutSubAvg, "Průměrné měsíční výdaje • klikněte pro detail")
                : Res(Nexio_Finance.Properties.Resources.AnalysisExpenseDonutSubDefault, "Kliknutím na kategorii zobrazíte podkategorie");

            var grouped = data.Where(t => t.Type == TransactionType.Expense && t.Category != null)
                .GroupBy(t => t.Category!.ParentCategory ?? t.Category!)
                .Select(g =>
                {
                    decimal sum = Math.Abs(g.Sum(t => t.ConvertedAmount));
                    return new CategoryChartItem
                    {
                        Id = g.Key.Id,
                        Name = g.Key.Name,
                        Amount = sum,
                        MonthlyAverage = _lastActiveMonthCount > 0 ? sum / _lastActiveMonthCount : 0m,
                        Count = g.Count()
                    };
                })
                .Where(x => x.Amount > 0)
                .OrderByDescending(x => x.Amount)
                .ToList();

            decimal total = grouped.Sum(x => x.Amount);
            decimal totalAvg = _lastActiveMonthCount > 0 ? total / _lastActiveMonthCount : 0m;

            SetDonutCenterDefault(isExpenseChart: true, total, totalAvg, grouped.Count, currencyCode);
            DrawDonut(ExpensePieCanvas, ExpenseLegend, grouped, total, totalAvg, currencyCode, isExpenseChart: true);
        }

        private void SetDonutCenterDefault(bool isExpenseChart, decimal total, decimal totalAvg, int categoryCount, string currencyCode)
        {
            TextBlock labelCtrl = isExpenseChart ? ExpenseDonutCenterLabel : IncomeDonutCenterLabel;
            TextBlock valueCtrl = isExpenseChart ? ExpenseDonutCenterValue : IncomeDonutCenterValue;
            TextBlock subCtrl = isExpenseChart ? ExpenseDonutCenterSub : IncomeDonutCenterSub;

            bool showAvg = _isYearlyMode && _isYearlyAverageMode && _lastActiveMonthCount > 0;

            if (_isYearlyMode)
            {
                if (showAvg)
                {
                    labelCtrl.Text = Res(Nexio_Finance.Properties.Resources.AnalysisDonutAvgLabel, "Ø / MĚSÍC");
                    valueCtrl.Text = $"{totalAvg:N0} {currencyCode}";
                    subCtrl.Text = total > 0
                        ? string.Format(Res(Nexio_Finance.Properties.Resources.AnalysisDonutYearSub, "Rok: {0}"), $"{total:N0}")
                        : "0 kategorií";
                }
                else
                {
                    labelCtrl.Text = string.Format(Res(Nexio_Finance.Properties.Resources.AnalysisDonutYearLabel, "ROK {0}"), _lastSelectedYear);
                    valueCtrl.Text = $"{total:N0} {currencyCode}";
                    subCtrl.Text = total > 0
                        ? $"Ø {totalAvg:N0} / měs."
                        : "0 kategorií";
                }
            }
            else
            {
                labelCtrl.Text = isExpenseChart
                    ? Res(Nexio_Finance.Properties.Resources.AnalysisDonutExpenseBadge, "NÁKLADY")
                    : Res(Nexio_Finance.Properties.Resources.AnalysisDonutIncomeBadge, "PŘÍJMY");
                valueCtrl.Text = $"{total:N0} {currencyCode}";
                subCtrl.Text = $"{categoryCount} {(categoryCount == 1 ? "kategorie" : "kategorií")}";
            }
        }

        private void DrawDonut(
            Canvas canvas, StackPanel legend,
            List<CategoryChartItem> items,
            decimal totalDecimal, decimal totalAvgDecimal,
            string currencyCode, bool isExpenseChart)
        {
            canvas.Children.Clear();
            legend.Children.Clear();

            double size = 164;
            Point center = new Point(size / 2, size / 2);
            double outerRadius = 76;
            double innerRadius = 55;
            double ringRadius = (outerRadius + innerRadius) / 2.0;
            double ringThickness = outerRadius - innerRadius;

            // Podkladový prstenec
            Ellipse bgRing = new Ellipse
            {
                Width = ringRadius * 2,
                Height = ringRadius * 2,
                Stroke = BrushFromHex("#F1F5F9"),
                StrokeThickness = ringThickness
            };
            Canvas.SetLeft(bgRing, center.X - ringRadius);
            Canvas.SetTop(bgRing, center.Y - ringRadius);
            canvas.Children.Add(bgRing);

            double total = (double)totalDecimal;
            if (total <= 0)
            {
                TextBlock emptyTxt = new TextBlock
                {
                    Text = _isYearlyMode
                        ? Res(Nexio_Finance.Properties.Resources.AnalysisNoDataYear, "Žádná data ve vybraném roce")
                        : Res(Nexio_Finance.Properties.Resources.AnalysisNoDataMonth, "Žádná data ve vybraném měsíci"),
                    Foreground = BrushFromHex("#94A3B8"),
                    FontSize = 13,
                    Margin = new Thickness(8, 20, 0, 0)
                };
                legend.Children.Add(emptyTxt);
                return;
            }

            bool showAvg = _isYearlyMode && _isYearlyAverageMode && _lastActiveMonthCount > 0;
            string avgSuffix = Res(Nexio_Finance.Properties.Resources.AnalysisAvgPerMonthSuffix, "/ měs.");
            double currentAngle = -Math.PI / 2;

            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                double share = (double)item.Amount / total;
                decimal displayAmount = showAvg ? item.MonthlyAverage : item.Amount;
                string hexColor = _colors[i % _colors.Length];
                Brush segmentBrush = BrushFromHex(hexColor);

                string itemTooltip = _isYearlyMode
                    ? $"{item.Name}\nRočně ({_lastSelectedYear}): {item.Amount:N2} {currencyCode} ({share:P1})\nØ měsíčně: {item.MonthlyAverage:N2} {currencyCode} ({item.Count}×)"
                    : $"{item.Name}: {item.Amount:N2} {currencyCode} ({share:P1})";

                double fullSliceAngle = share * 2 * Math.PI;
                double sliceGap = items.Count > 1 ? Math.Min(0.025, fullSliceAngle * 0.35) : 0;
                double sweepAngle = Math.Max(0.008, fullSliceAngle - sliceGap);
                double startAngle = currentAngle + (sliceGap / 2.0);
                double endAngle = startAngle + sweepAngle;
                currentAngle += fullSliceAngle;

                UIElement sliceElement;

                if (items.Count == 1)
                {
                    Ellipse fullRing = new Ellipse
                    {
                        Width = ringRadius * 2,
                        Height = ringRadius * 2,
                        Stroke = segmentBrush,
                        StrokeThickness = ringThickness,
                        Cursor = isExpenseChart ? Cursors.Hand : Cursors.Arrow,
                        ToolTip = itemTooltip
                    };
                    Canvas.SetLeft(fullRing, center.X - ringRadius);
                    Canvas.SetTop(fullRing, center.Y - ringRadius);
                    sliceElement = fullRing;
                }
                else
                {
                    Path slicePath = CreateDonutSlice(center, outerRadius, innerRadius, startAngle, endAngle, segmentBrush);
                    slicePath.Cursor = isExpenseChart ? Cursors.Hand : Cursors.Arrow;
                    slicePath.ToolTip = itemTooltip;

                    // Interaktivní Hover efekt na výseči
                    slicePath.MouseEnter += (s, e) =>
                    {
                        slicePath.Opacity = 0.85;
                        if (isExpenseChart)
                        {
                            ExpenseDonutCenterLabel.Text = item.Name.ToUpperInvariant();
                            ExpenseDonutCenterValue.Text = $"{displayAmount:N0} {currencyCode}";
                            ExpenseDonutCenterSub.Text = $"{share:P1}";
                        }
                        else
                        {
                            IncomeDonutCenterLabel.Text = item.Name.ToUpperInvariant();
                            IncomeDonutCenterValue.Text = $"{displayAmount:N0} {currencyCode}";
                            IncomeDonutCenterSub.Text = $"{share:P1}";
                        }
                    };
                    slicePath.MouseLeave += (s, e) =>
                    {
                        slicePath.Opacity = 1.0;
                        SetDonutCenterDefault(isExpenseChart, totalDecimal, totalAvgDecimal, items.Count, currencyCode);
                    };

                    sliceElement = slicePath;
                }

                if (isExpenseChart)
                {
                    int catId = item.Id;
                    string catName = item.Name;
                    sliceElement.MouseLeftButtonUp += (s, e) => TriggerCategoryDrillDown(catId, catName);
                }

                canvas.Children.Add(sliceElement);

                // Čistý 2-řádkový Fintech řádek legendy (100% čitelnost kategorií i při 1200×800)
                Border rowBorder = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 6, 10, 6),
                    Margin = new Thickness(0, 0, 4, 6),
                    Background = BrushFromHex("#F8FAFC"),
                    BorderBrush = BrushFromHex("#F1F5F9"),
                    BorderThickness = new Thickness(1),
                    Cursor = isExpenseChart ? Cursors.Hand : Cursors.Arrow,
                    ToolTip = itemTooltip
                };

                Grid rowGrid = new Grid();
                rowGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                rowGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                // Řádek 0: Barevná tečka + Název kategorie + Procentuální badge
                Grid topLine = new Grid();
                topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                topLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Border colorDot = new Border
                {
                    Width = 8,
                    Height = 8,
                    CornerRadius = new CornerRadius(4),
                    Background = segmentBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                };
                Grid.SetColumn(colorDot, 0);
                topLine.Children.Add(colorDot);

                TextBlock nameBlock = new TextBlock
                {
                    Text = item.Name,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = BrushFromHex("#1E293B"),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 0, 6, 0)
                };
                Grid.SetColumn(nameBlock, 1);
                topLine.Children.Add(nameBlock);

                Border pctBadge = new Border
                {
                    Background = BrushFromHex("#FFFFFF"),
                    BorderBrush = BrushFromHex("#E2E8F0"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(5, 1, 5, 1),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                pctBadge.Child = new TextBlock
                {
                    Text = $"{share * 100:N1}%",
                    FontSize = 10.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = segmentBrush,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                Grid.SetColumn(pctBadge, 2);
                topLine.Children.Add(pctBadge);

                Grid.SetRow(topLine, 0);
                rowGrid.Children.Add(topLine);

                // Řádek 1: Částka přesně zarovnaná pod první písmeno názvu kategorie
                TextBlock amountBlock = new TextBlock
                {
                    Margin = new Thickness(16, 2, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                amountBlock.Inlines.Add(new Run($"{displayAmount:N0} {currencyCode}")
                {
                    FontSize = 12.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = BrushFromHex("#0F172A")
                });
                if (showAvg)
                {
                    amountBlock.Inlines.Add(new Run($" {avgSuffix}")
                    {
                        FontSize = 10.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = BrushFromHex("#64748B")
                    });
                }

                Grid.SetRow(amountBlock, 1);
                rowGrid.Children.Add(amountBlock);

                rowBorder.Child = rowGrid;

                rowBorder.MouseEnter += (s, e) => rowBorder.Background = BrushFromHex("#EFF6FF");
                rowBorder.MouseLeave += (s, e) => rowBorder.Background = BrushFromHex("#F8FAFC");

                if (isExpenseChart)
                {
                    int catId = item.Id;
                    string catName = item.Name;
                    rowBorder.MouseLeftButtonUp += (s, e) => TriggerCategoryDrillDown(catId, catName);
                }

                legend.Children.Add(rowBorder);
            }
        }

        private Path CreateDonutSlice(Point center, double outerRadius, double innerRadius, double startAngle, double endAngle, Brush fill)
        {
            bool isLargeArc = (endAngle - startAngle) > Math.PI;

            Point outerStart = new Point(center.X + outerRadius * Math.Cos(startAngle), center.Y + outerRadius * Math.Sin(startAngle));
            Point outerEnd = new Point(center.X + outerRadius * Math.Cos(endAngle), center.Y + outerRadius * Math.Sin(endAngle));
            Point innerEnd = new Point(center.X + innerRadius * Math.Cos(endAngle), center.Y + innerRadius * Math.Sin(endAngle));
            Point innerStart = new Point(center.X + innerRadius * Math.Cos(startAngle), center.Y + innerRadius * Math.Sin(startAngle));

            PathFigure figure = new PathFigure { StartPoint = outerStart, IsClosed = true };
            figure.Segments.Add(new ArcSegment(outerEnd, new Size(outerRadius, outerRadius), 0, isLargeArc, SweepDirection.Clockwise, true));
            figure.Segments.Add(new LineSegment(innerEnd, true));
            figure.Segments.Add(new ArcSegment(innerStart, new Size(innerRadius, innerRadius), 0, isLargeArc, SweepDirection.Counterclockwise, true));

            PathGeometry geometry = new PathGeometry();
            geometry.Figures.Add(figure);

            return new Path
            {
                Fill = fill,
                Data = geometry
            };
        }

        private void TriggerCategoryDrillDown(int categoryId, string categoryName)
        {
            _drillDownCategoryId = categoryId;
            _drillDownCategoryName = categoryName;
            BackButton.Visibility = Visibility.Visible;
            DrillDownHintBadge.Visibility = Visibility.Collapsed;
            UpdateBarChartHeader();
            DrawBarChart(_lastConvertedData);
        }

        // ==========================================
        // RESPONZIVNÍ DVOUSLOUPCOVÝ BREAKDOWN VÝDAJŮ PŘES CELOU ŠÍŘKU
        // ==========================================
        private void DrawBarChart(List<ChartTransactionItem> data)
        {
            if (ExpenseBarCanvas == null) return;
            ExpenseBarCanvas.Children.Clear();

            var targetCurrency = CurrencyComboBox?.SelectedItem as Currency;
            string currencyCode = targetCurrency?.Code ?? "CZK";

            var relevantData = data.Where(t => t.Type == TransactionType.Expense && t.Category != null).ToList();
            var grouped = new List<CategoryChartItem>();

            if (_drillDownCategoryId == null)
            {
                grouped = relevantData
                    .GroupBy(t => t.Category!.ParentCategory ?? t.Category!)
                    .Select(g =>
                    {
                        decimal sum = Math.Abs(g.Sum(t => t.ConvertedAmount));
                        return new CategoryChartItem
                        {
                            Id = g.Key.Id,
                            Name = g.Key.Name,
                            Amount = sum,
                            MonthlyAverage = _lastActiveMonthCount > 0 ? sum / _lastActiveMonthCount : 0m,
                            Count = g.Count()
                        };
                    })
                    .Where(x => x.Amount > 0)
                    .OrderByDescending(x => x.Amount)
                    .ToList();
            }
            else
            {
                grouped = relevantData
                    .Where(t => t.Category!.ParentCategoryId == _drillDownCategoryId || t.Category!.Id == _drillDownCategoryId)
                    .GroupBy(t => t.Category!)
                    .Select(g =>
                    {
                        decimal sum = Math.Abs(g.Sum(t => t.ConvertedAmount));
                        return new CategoryChartItem
                        {
                            Id = g.Key.Id,
                            Name = g.Key.Name,
                            Amount = sum,
                            MonthlyAverage = _lastActiveMonthCount > 0 ? sum / _lastActiveMonthCount : 0m,
                            Count = g.Count()
                        };
                    })
                    .Where(x => x.Amount > 0)
                    .OrderByDescending(x => x.Amount)
                    .ToList();
            }

            double canvasWidth = ExpenseBarCanvas.ActualWidth > 100 ? ExpenseBarCanvas.ActualWidth : 840;

            if (grouped.Count == 0)
            {
                ExpenseBarCanvas.Height = 90;
                TextBlock emptyBlock = new TextBlock
                {
                    Text = _isYearlyMode
                        ? Res(Nexio_Finance.Properties.Resources.AnalysisNoDataYear, "Žádná data ve vybraném roce")
                        : "Žádné výdaje k zobrazení pro vybrané období.",
                    FontSize = 13,
                    Foreground = BrushFromHex("#94A3B8")
                };
                Canvas.SetLeft(emptyBlock, 10);
                Canvas.SetTop(emptyBlock, 30);
                ExpenseBarCanvas.Children.Add(emptyBlock);
                return;
            }

            bool showAvg = _isYearlyMode && _isYearlyAverageMode && _lastActiveMonthCount > 0;
            string avgSuffix = Res(Nexio_Finance.Properties.Resources.AnalysisAvgPerMonthSuffix, "/ měs.");

            double maxAmount = (double)grouped.Max(g => g.Amount);
            double totalExpense = (double)grouped.Sum(g => g.Amount);
            if (maxAmount <= 0) maxAmount = 1;
            if (totalExpense <= 0) totalExpense = 1;

            int columns = (canvasWidth >= 760 && grouped.Count > 1) ? 2 : 1;
            double colGap = 20;
            double colWidth = columns == 2 ? (canvasWidth - colGap) / 2.0 : canvasWidth;
            double rowHeight = _isYearlyMode ? 84 : 62;
            double rowGap = 12;

            int rows = (int)Math.Ceiling(grouped.Count / (double)columns);
            ExpenseBarCanvas.Height = Math.Max(100, rows * (rowHeight + rowGap));

            for (int i = 0; i < grouped.Count; i++)
            {
                var item = grouped[i];
                int col = i % columns;
                int row = i / columns;

                double x = col * (colWidth + colGap);
                double y = row * (rowHeight + rowGap);

                string hexColor = _colors[i % _colors.Length];
                Brush accentBrush = BrushFromHex(hexColor);
                double shareOfTotal = (double)item.Amount / totalExpense;
                double barRatio = (double)item.Amount / maxAmount;
                decimal displayAmount = showAvg ? item.MonthlyAverage : item.Amount;

                Border itemCard = new Border
                {
                    Width = colWidth,
                    Height = rowHeight,
                    Background = BrushFromHex("#F8FAFC"),
                    BorderBrush = BrushFromHex("#E2E8F0"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(14, 10, 14, 10),
                    Cursor = _drillDownCategoryId == null ? Cursors.Hand : Cursors.Arrow,
                    Tag = item.Id,
                    ToolTip = _isYearlyMode
                        ? $"{item.Name}\nRočně ({_lastSelectedYear}): {item.Amount:N2} {currencyCode} ({shareOfTotal:P1})\nØ měsíčně: {item.MonthlyAverage:N2} {currencyCode} ({item.Count}×)"
                        : null
                };

                Grid innerGrid = new Grid();
                innerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                innerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                if (_isYearlyMode)
                    innerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                // Horní řádek: Pořadí + Název kategorie (s TextTrimming) + Počet transakcí vlevo, Částka + % vpravo
                Grid topRow = new Grid();
                topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Grid leftInfo = new Grid
                {
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 10, 0)
                };
                leftInfo.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                leftInfo.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                leftInfo.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Border rankBadge = new Border
                {
                    Width = 22,
                    Height = 22,
                    CornerRadius = new CornerRadius(6),
                    Background = accentBrush,
                    Margin = new Thickness(0, 0, 9, 0)
                };
                rankBadge.Child = new TextBlock
                {
                    Text = $"{i + 1}",
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(rankBadge, 0);
                leftInfo.Children.Add(rankBadge);

                TextBlock catTitle = new TextBlock
                {
                    Text = item.Name,
                    FontSize = 13.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = BrushFromHex("#0F172A"),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 0, 6, 0)
                };
                Grid.SetColumn(catTitle, 1);
                leftInfo.Children.Add(catTitle);

                TextBlock txCountText = new TextBlock
                {
                    Text = $"({item.Count}×)",
                    FontSize = 11.5,
                    Foreground = BrushFromHex("#64748B"),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(txCountText, 2);
                leftInfo.Children.Add(txCountText);

                Grid.SetColumn(leftInfo, 0);
                topRow.Children.Add(leftInfo);

                StackPanel rightInfo = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                TextBlock amountLbl = new TextBlock
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                };
                amountLbl.Inlines.Add(new Run($"{displayAmount:N2} {currencyCode}")
                {
                    FontSize = 13.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = BrushFromHex("#0F172A")
                });
                if (showAvg)
                {
                    amountLbl.Inlines.Add(new Run($" {avgSuffix}")
                    {
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = BrushFromHex("#64748B")
                    });
                }
                rightInfo.Children.Add(amountLbl);

                TextBlock pctLbl = new TextBlock
                {
                    Text = $"{shareOfTotal * 100:N1} %",
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = accentBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    MinWidth = 44,
                    TextAlignment = TextAlignment.Right
                };
                rightInfo.Children.Add(pctLbl);

                Grid.SetColumn(rightInfo, 1);
                topRow.Children.Add(rightInfo);

                Grid.SetRow(topRow, 0);
                innerGrid.Children.Add(topRow);

                // Prostřední řádek: Progress bar přes celou šířku karty
                double trackWidth = Math.Max(60, colWidth - 30);
                Border trackBar = new Border
                {
                    Height = 7,
                    Width = trackWidth,
                    Background = BrushFromHex("#E2E8F0"),
                    CornerRadius = new CornerRadius(3.5),
                    Margin = new Thickness(0, 7, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left
                };

                Border fillBar = new Border
                {
                    Height = 7,
                    Width = Math.Max(6, trackWidth * barRatio),
                    Background = accentBrush,
                    CornerRadius = new CornerRadius(3.5),
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                trackBar.Child = fillBar;

                Grid.SetRow(trackBar, 1);
                innerGrid.Children.Add(trackBar);

                // Spodní mikro-řádek (jen v Ročním režimu): Ø měsíčně nebo Celkem za rok zarovnaný doprava
                if (_isYearlyMode)
                {
                    string secondaryText = showAvg
                        ? $"{string.Format(Res(Nexio_Finance.Properties.Resources.AnalysisYearTotalLabel, "Celkem za {0}"), _lastSelectedYear)}: {item.Amount:N0} {currencyCode}"
                        : $"Ø {item.MonthlyAverage:N0} {currencyCode} / měsíc";

                    TextBlock secondaryLine = new TextBlock
                    {
                        Text = secondaryText,
                        FontSize = 11,
                        FontWeight = showAvg ? FontWeights.Medium : FontWeights.SemiBold,
                        Foreground = BrushFromHex("#64748B"),
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Margin = new Thickness(0, 6, 0, 0)
                    };
                    Grid.SetRow(secondaryLine, 2);
                    innerGrid.Children.Add(secondaryLine);
                }

                itemCard.Child = innerGrid;

                itemCard.MouseEnter += (s, e) =>
                {
                    itemCard.Background = BrushFromHex("#EFF6FF");
                    itemCard.BorderBrush = BrushFromHex("#BFDBFE");
                };
                itemCard.MouseLeave += (s, e) =>
                {
                    itemCard.Background = BrushFromHex("#F8FAFC");
                    itemCard.BorderBrush = BrushFromHex("#E2E8F0");
                };

                if (_drillDownCategoryId == null)
                {
                    int catId = item.Id;
                    string catName = item.Name;
                    itemCard.MouseLeftButtonUp += (s, e) => TriggerCategoryDrillDown(catId, catName);
                }

                Canvas.SetLeft(itemCard, x);
                Canvas.SetTop(itemCard, y);
                ExpenseBarCanvas.Children.Add(itemCard);
            }
        }

        // ==========================================
        // SROVNÁVACÍ GRAF CASHFLOW (PŘÍJMY VS. NÁKLADY + ČISTÁ BILANCE)
        // ==========================================
        private static string FormatCompactValue(decimal value)
        {
            decimal abs = Math.Abs(value);
            string sign = value < 0 ? "-" : "";
            if (abs >= 1_000_000m) return $"{sign}{abs / 1_000_000m:N1}M";
            if (abs >= 1_000m) return $"{sign}{abs / 1_000m:N0}k";
            return $"{sign}{abs:N0}";
        }

        private void DrawIncomeTrendChart(Currency targetCurrency, decimal targetRate)
        {
            if (IncomeTrendCanvas == null) return;
            IncomeTrendCanvas.Children.Clear();

            int selectedYear = YearComboBox.SelectedItem is int y ? y : DateTime.Now.Year;

            if (_isYearlyMode)
            {
                CashflowTitleText.Text = string.Format(
                    Res(Nexio_Finance.Properties.Resources.AnalysisCashflowYearlyTitle, "Měsíční cashflow — Rok {0}"),
                    selectedYear);
                CashflowSubtitleText.Text = string.Format(
                    Res(Nexio_Finance.Properties.Resources.AnalysisCashflowYearlySubtitle, "Měsíční průběh roku {0} s vyznačeným průměrem (kliknutím na měsíc otevřete jeho detail)"),
                    selectedYear);
                CashflowAvgLegendItem.Visibility = Visibility.Visible;

                DrawYearlyCashflowChart(selectedYear, targetCurrency, targetRate);
            }
            else
            {
                CashflowTitleText.Text = Res(Nexio_Finance.Properties.Resources.AnalysisIncomeTrend, "Vývoj příjmů v čase (všechny měsíce)");
                CashflowSubtitleText.Text = Res(Nexio_Finance.Properties.Resources.AnalysisCashflowMonthlySubtitle, "Měsíční srovnání příjmů, výdajů a čistého cashflow (kliknutím na měsíc přepnete detail nahoře)");
                CashflowAvgLegendItem.Visibility = Visibility.Collapsed;

                DrawMonthlyCashflowChart(targetCurrency, targetRate);
            }
        }

        private void DrawYearlyCashflowChart(int selectedYear, Currency targetCurrency, decimal targetRate)
        {
            var yearTxs = _allTransactions
                .Where(t => t.Type != TransactionType.Transfer && t.Date.Year == selectedYear)
                .ToList();

            var monthlyStats = Enumerable.Range(1, 12).Select(m =>
            {
                var txs = yearTxs.Where(t => t.Date.Month == m).ToList();
                decimal inc = txs.Where(t => t.Type == TransactionType.Income).Sum(t => ConvertAmount(t, targetRate));
                decimal exp = Math.Abs(txs.Where(t => t.Type == TransactionType.Expense).Sum(t => ConvertAmount(t, targetRate)));
                return new
                {
                    Month = m,
                    HasActivity = txs.Count > 0,
                    Income = inc,
                    Expense = exp,
                    Net = inc - exp
                };
            }).ToList();

            double chartTop = 24;
            double chartBottom = 34;
            double chartHeight = 165;
            double totalHeight = chartTop + chartHeight + chartBottom;
            IncomeTrendCanvas.Height = totalHeight;

            double viewerWidth = CashflowScrollViewer?.ActualWidth > 100 ? CashflowScrollViewer.ActualWidth : 840;
            double leftPad = 10;
            double rightBadgeArea = 74; // Čistý prostor vpravo pro štítky čárkovaných linií průměru
            double plotWidth = Math.Max(520, viewerWidth - leftPad - rightBadgeArea);
            double slotWidth = plotWidth / 12.0;
            double canvasWidth = leftPad + plotWidth + rightBadgeArea;
            IncomeTrendCanvas.Width = canvasWidth;

            double maxVal = (double)monthlyStats.Max(g => Math.Max(g.Income, g.Expense));
            bool hasAnyData = monthlyStats.Any(m => m.HasActivity);
            if (maxVal <= 0) maxVal = 1;

            // Jemné horizontální mřížkové linky
            for (int l = 0; l <= 3; l++)
            {
                double lineY = chartTop + (chartHeight / 3.0) * l;
                Line gridLine = new Line
                {
                    X1 = leftPad,
                    Y1 = lineY,
                    X2 = leftPad + plotWidth,
                    Y2 = lineY,
                    Stroke = BrushFromHex("#F1F5F9"),
                    StrokeThickness = 1
                };
                IncomeTrendCanvas.Children.Add(gridLine);
            }

            LinearGradientBrush incBrush = new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#10B981"),
                (Color)ColorConverter.ConvertFromString("#059669"),
                new Point(0, 0), new Point(0, 1));

            LinearGradientBrush expBrush = new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#F87171"),
                (Color)ColorConverter.ConvertFromString("#EF4444"),
                new Point(0, 0), new Point(0, 1));

            double singleBarWidth = Math.Clamp(slotWidth * 0.30, 12, 22);
            double barGap = 4;
            var netPoints = new List<Point>();

            for (int i = 0; i < 12; i++)
            {
                var item = monthlyStats[i];
                double slotLeft = leftPad + i * slotWidth;
                double centerX = slotLeft + slotWidth / 2.0;
                string shortMonth = GetCapitalizedShortMonthName(item.Month);
                string fullMonth = GetCapitalizedMonthName(item.Month);

                string tooltipText = item.HasActivity
                    ? $"{fullMonth} {selectedYear}\nPříjmy: {item.Income:N0} {targetCurrency.Code}\nNáklady: {item.Expense:N0} {targetCurrency.Code}\nBilance: {(item.Net >= 0 ? "+" : "")}{item.Net:N0} {targetCurrency.Code}\n(Kliknutím otevřete měsíční detail)"
                    : $"{fullMonth} {selectedYear}\nŽádná aktivita v měsíci\n(Kliknutím přejdete na měsíc)";

                Border slotHitArea = new Border
                {
                    Width = Math.Max(20, slotWidth - 4),
                    Height = totalHeight - 8,
                    CornerRadius = new CornerRadius(8),
                    Background = Brushes.Transparent,
                    BorderBrush = Brushes.Transparent,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    ToolTip = tooltipText
                };

                int targetM = item.Month;
                slotHitArea.MouseEnter += (s, e) =>
                {
                    slotHitArea.Background = BrushFromHex("#F8FAFC");
                    slotHitArea.BorderBrush = BrushFromHex("#E2E8F0");
                };
                slotHitArea.MouseLeave += (s, e) =>
                {
                    slotHitArea.Background = Brushes.Transparent;
                    slotHitArea.BorderBrush = Brushes.Transparent;
                };
                slotHitArea.MouseLeftButtonUp += (s, e) => JumpToMonthlyView(selectedYear, targetM);

                Canvas.SetLeft(slotHitArea, slotLeft + 2);
                Canvas.SetTop(slotHitArea, 4);
                IncomeTrendCanvas.Children.Add(slotHitArea);

                if (!item.HasActivity)
                {
                    // Prázdný měsíc — jen subtilní 2px základna
                    Rectangle emptyBase = new Rectangle
                    {
                        Width = singleBarWidth * 2 + barGap,
                        Height = 2,
                        Fill = BrushFromHex("#E2E8F0"),
                        RadiusX = 1,
                        RadiusY = 1,
                        IsHitTestVisible = false
                    };
                    Canvas.SetLeft(emptyBase, centerX - (singleBarWidth * 2 + barGap) / 2.0);
                    Canvas.SetTop(emptyBase, chartTop + chartHeight - 2);
                    IncomeTrendCanvas.Children.Add(emptyBase);
                }
                else
                {
                    double incHeight = item.Income > 0 ? Math.Max(4, ((double)item.Income / maxVal) * chartHeight) : 2;
                    Rectangle incBar = new Rectangle
                    {
                        Width = singleBarWidth,
                        Height = incHeight,
                        Fill = item.Income > 0 ? (Brush)incBrush : BrushFromHex("#E2E8F0"),
                        RadiusX = 3,
                        RadiusY = 3,
                        IsHitTestVisible = false
                    };
                    Canvas.SetLeft(incBar, centerX - singleBarWidth - barGap / 2.0);
                    Canvas.SetTop(incBar, chartTop + chartHeight - incHeight);
                    IncomeTrendCanvas.Children.Add(incBar);

                    double expHeight = item.Expense > 0 ? Math.Max(4, ((double)item.Expense / maxVal) * chartHeight) : 2;
                    Rectangle expBar = new Rectangle
                    {
                        Width = singleBarWidth,
                        Height = expHeight,
                        Fill = item.Expense > 0 ? (Brush)expBrush : BrushFromHex("#E2E8F0"),
                        RadiusX = 3,
                        RadiusY = 3,
                        IsHitTestVisible = false
                    };
                    Canvas.SetLeft(expBar, centerX + barGap / 2.0);
                    Canvas.SetTop(expBar, chartTop + chartHeight - expHeight);
                    IncomeTrendCanvas.Children.Add(expBar);

                    // Kompaktní hodnota nad vyšším sloupcem (bez matoucího "0k" při nulovém příjmu)
                    double tallerHeight = Math.Max(incHeight, expHeight);
                    string topLabel = item.Income > 0
                        ? FormatCompactValue(item.Income)
                        : (item.Expense > 0 ? FormatCompactValue(-item.Expense) : string.Empty);

                    if (!string.IsNullOrEmpty(topLabel))
                    {
                        Grid labelHost = new Grid
                        {
                            Width = slotWidth,
                            IsHitTestVisible = false
                        };
                        Border labelPill = new Border
                        {
                            Background = BrushFromHex("#F2FFFFFF"),
                            CornerRadius = new CornerRadius(3),
                            Padding = new Thickness(3, 0, 3, 0),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            IsHitTestVisible = false,
                            Child = new TextBlock
                            {
                                Text = topLabel,
                                FontSize = 10,
                                FontWeight = FontWeights.SemiBold,
                                Foreground = BrushFromHex(item.Income > 0 ? "#64748B" : "#DC2626"),
                                TextAlignment = TextAlignment.Center
                            }
                        };
                        labelHost.Children.Add(labelPill);
                        Panel.SetZIndex(labelHost, 5);
                        Canvas.SetLeft(labelHost, slotLeft);
                        Canvas.SetTop(labelHost, Math.Max(2, chartTop + chartHeight - tallerHeight - 16));
                        IncomeTrendCanvas.Children.Add(labelHost);
                    }

                    // Bod čisté bilance pro aktivní měsíce
                    double clampedNet = Math.Clamp((double)item.Net, 0, maxVal);
                    double netY = chartTop + chartHeight - (clampedNet / maxVal) * chartHeight;
                    netPoints.Add(new Point(centerX, netY));
                }

                // Popisek měsíce (Led..Pro)
                TextBlock monthLbl = new TextBlock
                {
                    Text = shortMonth,
                    FontSize = 11,
                    FontWeight = item.HasActivity ? FontWeights.SemiBold : FontWeights.Medium,
                    Foreground = BrushFromHex(item.HasActivity ? "#475569" : "#CBD5E1"),
                    Width = slotWidth,
                    TextAlignment = TextAlignment.Center,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(monthLbl, slotLeft);
                Canvas.SetTop(monthLbl, chartTop + chartHeight + 8);
                IncomeTrendCanvas.Children.Add(monthLbl);
            }

            // Křivka čisté bilance přes aktivní měsíce (oříznutá tak, aby nikdy nepodlezla základnu sloupců)
            if (netPoints.Count >= 2)
            {
                Path netCurve = new Path
                {
                    Data = CreateSmoothSplineGeometry(netPoints, isClosedArea: false, 0, minY: chartTop, maxY: chartTop + chartHeight),
                    Stroke = BrushFromHex("#3B82F6"),
                    StrokeThickness = 2.2,
                    IsHitTestVisible = false
                };
                Panel.SetZIndex(netCurve, 3);
                IncomeTrendCanvas.Children.Add(netCurve);

                foreach (var pt in netPoints)
                {
                    Ellipse dot = new Ellipse
                    {
                        Width = 6,
                        Height = 6,
                        Fill = Brushes.White,
                        Stroke = BrushFromHex("#3B82F6"),
                        StrokeThickness = 2,
                        IsHitTestVisible = false
                    };
                    Panel.SetZIndex(dot, 4);
                    Canvas.SetLeft(dot, pt.X - 3);
                    Canvas.SetTop(dot, pt.Y - 3);
                    IncomeTrendCanvas.Children.Add(dot);
                }
            }

            // 2 čárkované vodorovné linie měsíčního průměru (Příjmy + Náklady) s kolizní pojistkou štítků
            if (hasAnyData)
            {
                int activeMonths = monthlyStats.Count(m => m.HasActivity);
                decimal avgInc = activeMonths > 0 ? monthlyStats.Sum(m => m.Income) / activeMonths : 0m;
                decimal avgExp = activeMonths > 0 ? monthlyStats.Sum(m => m.Expense) / activeMonths : 0m;

                double incLineY = chartTop + chartHeight - ((double)avgInc / maxVal) * chartHeight;
                double expLineY = chartTop + chartHeight - ((double)avgExp / maxVal) * chartHeight;

                bool drawIncAvg = avgInc > 0;
                bool drawExpAvg = avgExp > 0;

                double incBadgeY = incLineY - 9;
                double expBadgeY = expLineY - 9;

                if (drawIncAvg && drawExpAvg && Math.Abs(incBadgeY - expBadgeY) < 20)
                {
                    double nudge = (20 - Math.Abs(incBadgeY - expBadgeY)) / 2.0 + 1;
                    if (incBadgeY <= expBadgeY)
                    {
                        incBadgeY -= nudge;
                        expBadgeY += nudge;
                    }
                    else
                    {
                        expBadgeY -= nudge;
                        incBadgeY += nudge;
                    }
                }

                incBadgeY = Math.Clamp(incBadgeY, 4, chartTop + chartHeight - 16);
                expBadgeY = Math.Clamp(expBadgeY, 4, chartTop + chartHeight - 16);

                if (drawIncAvg)
                {
                    DrawAverageReferenceLine(
                        leftPad, leftPad + plotWidth, incLineY, incBadgeY,
                        "#10B981", "#ECFDF5", "#A7F3D0", "#059669",
                        $"Ø {FormatCompactValue(avgInc)}");
                }

                if (drawExpAvg)
                {
                    DrawAverageReferenceLine(
                        leftPad, leftPad + plotWidth, expLineY, expBadgeY,
                        "#EF4444", "#FEF2F2", "#FECACA", "#DC2626",
                        $"Ø {FormatCompactValue(avgExp)}");
                }
            }
        }

        private void DrawAverageReferenceLine(
            double xStart, double xEnd, double lineY, double badgeTopY,
            string lineHex, string badgeBgHex, string badgeBorderHex, string badgeTextHex, string labelText)
        {
            Line avgLine = new Line
            {
                X1 = xStart,
                Y1 = lineY,
                X2 = xEnd,
                Y2 = lineY,
                Stroke = BrushFromHex(lineHex),
                StrokeThickness = 1.5,
                StrokeDashArray = new DoubleCollection(new double[] { 5, 4 }),
                Opacity = 0.8,
                IsHitTestVisible = false
            };
            Panel.SetZIndex(avgLine, 2);
            IncomeTrendCanvas.Children.Add(avgLine);

            Border badge = new Border
            {
                Background = BrushFromHex(badgeBgHex),
                BorderBrush = BrushFromHex(badgeBorderHex),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 2, 6, 2),
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = labelText,
                    FontSize = 10,
                    FontWeight = FontWeights.Bold,
                    Foreground = BrushFromHex(badgeTextHex)
                }
            };
            Canvas.SetLeft(badge, xEnd + 6);
            Canvas.SetTop(badge, badgeTopY);
            IncomeTrendCanvas.Children.Add(badge);
        }

        private void JumpToMonthlyView(int year, int month)
        {
            EnsureYearInComboBox(year);

            ModeMonthlyRadio.Checked -= PeriodMode_Changed;
            ModeYearlyRadio.Checked -= PeriodMode_Changed;
            YearComboBox.SelectionChanged -= Filter_SelectionChanged;
            MonthComboBox.SelectionChanged -= Filter_SelectionChanged;

            _isYearlyMode = false;
            ModeMonthlyRadio.IsChecked = true;
            YearComboBox.SelectedItem = year;
            MonthComboBox.SelectedValue = month;
            UpdateHeaderControlsForMode();

            ModeMonthlyRadio.Checked += PeriodMode_Changed;
            ModeYearlyRadio.Checked += PeriodMode_Changed;
            YearComboBox.SelectionChanged += Filter_SelectionChanged;
            MonthComboBox.SelectionChanged += Filter_SelectionChanged;

            Filter_SelectionChanged(this, null!);
        }

        private void DrawMonthlyCashflowChart(Currency targetCurrency, decimal targetRate)
        {
            var nonTransfers = _allTransactions.Where(t => t.Type != TransactionType.Transfer).ToList();
            if (!nonTransfers.Any()) return;

            var grouped = nonTransfers
                .GroupBy(t => new { t.Date.Year, t.Date.Month })
                .Select(g =>
                {
                    decimal inc = g.Where(t => t.Type == TransactionType.Income).Sum(t => ConvertAmount(t, targetRate));
                    decimal exp = Math.Abs(g.Where(t => t.Type == TransactionType.Expense).Sum(t => ConvertAmount(t, targetRate)));
                    return new
                    {
                        Year = g.Key.Year,
                        Month = g.Key.Month,
                        Income = inc,
                        Expense = exp,
                        Net = inc - exp
                    };
                })
                .OrderBy(x => x.Year).ThenBy(x => x.Month)
                .ToList();

            if (!grouped.Any()) return;

            int selectedYear = YearComboBox.SelectedItem is int y ? y : -1;
            int selectedMonth = GetSelectedMonth();

            double chartTop = 24;
            double chartBottom = 34;
            double chartHeight = 165;
            double totalHeight = chartTop + chartHeight + chartBottom;
            IncomeTrendCanvas.Height = totalHeight;

            double maxVal = (double)grouped.Max(g => Math.Max(g.Income, g.Expense));
            if (maxVal <= 0) maxVal = 1;

            double viewerWidth = CashflowScrollViewer?.ActualWidth > 100 ? CashflowScrollViewer.ActualWidth : 840;
            double minGroupSlot = 68;
            double slotWidth = Math.Max(minGroupSlot, (viewerWidth - 40) / Math.Max(1, grouped.Count));
            double canvasWidth = Math.Max(viewerWidth, grouped.Count * slotWidth + 40);
            IncomeTrendCanvas.Width = canvasWidth;

            for (int l = 0; l <= 3; l++)
            {
                double lineY = chartTop + (chartHeight / 3.0) * l;
                Line gridLine = new Line
                {
                    X1 = 0,
                    Y1 = lineY,
                    X2 = canvasWidth,
                    Y2 = lineY,
                    Stroke = BrushFromHex("#F1F5F9"),
                    StrokeThickness = 1
                };
                IncomeTrendCanvas.Children.Add(gridLine);
            }

            var netPoints = new List<Point>();

            LinearGradientBrush incBrush = new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#10B981"),
                (Color)ColorConverter.ConvertFromString("#059669"),
                new Point(0, 0), new Point(0, 1));

            LinearGradientBrush expBrush = new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#F87171"),
                (Color)ColorConverter.ConvertFromString("#EF4444"),
                new Point(0, 0), new Point(0, 1));

            double singleBarWidth = Math.Clamp(slotWidth * 0.28, 14, 24);
            double barGap = 4;

            for (int i = 0; i < grouped.Count; i++)
            {
                var item = grouped[i];
                double slotLeft = 20 + i * slotWidth;
                double centerX = slotLeft + slotWidth / 2.0;

                bool isSelectedMonth = (item.Year == selectedYear && item.Month == selectedMonth);

                Border slotHighlight = new Border
                {
                    Width = slotWidth - 6,
                    Height = totalHeight - 8,
                    CornerRadius = new CornerRadius(8),
                    Background = isSelectedMonth ? BrushFromHex("#EFF6FF") : Brushes.Transparent,
                    BorderBrush = isSelectedMonth ? BrushFromHex("#BFDBFE") : Brushes.Transparent,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    ToolTip = $"{item.Month:00}/{item.Year}\nPříjmy: {item.Income:N0} {targetCurrency.Code}\nNáklady: {item.Expense:N0} {targetCurrency.Code}\nBilance: {(item.Net >= 0 ? "+" : "")}{item.Net:N0} {targetCurrency.Code}\n(Kliknutím přepnete filtr období)"
                };

                int targetY = item.Year;
                int targetM = item.Month;
                slotHighlight.MouseEnter += (s, e) =>
                {
                    if (!(targetY == selectedYear && targetM == selectedMonth))
                        slotHighlight.Background = BrushFromHex("#F8FAFC");
                };
                slotHighlight.MouseLeave += (s, e) =>
                {
                    if (!(targetY == selectedYear && targetM == selectedMonth))
                        slotHighlight.Background = Brushes.Transparent;
                };
                slotHighlight.MouseLeftButtonUp += (s, e) => JumpToMonthlyView(targetY, targetM);

                Canvas.SetLeft(slotHighlight, slotLeft + 3);
                Canvas.SetTop(slotHighlight, 4);
                IncomeTrendCanvas.Children.Add(slotHighlight);

                double incHeight = item.Income > 0 ? Math.Max(4, ((double)item.Income / maxVal) * chartHeight) : 2;
                Rectangle incBar = new Rectangle
                {
                    Width = singleBarWidth,
                    Height = incHeight,
                    Fill = item.Income > 0 ? (Brush)incBrush : BrushFromHex("#E2E8F0"),
                    RadiusX = 4,
                    RadiusY = 4,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(incBar, centerX - singleBarWidth - barGap / 2.0);
                Canvas.SetTop(incBar, chartTop + chartHeight - incHeight);
                IncomeTrendCanvas.Children.Add(incBar);

                double expHeight = item.Expense > 0 ? Math.Max(4, ((double)item.Expense / maxVal) * chartHeight) : 2;
                Rectangle expBar = new Rectangle
                {
                    Width = singleBarWidth,
                    Height = expHeight,
                    Fill = item.Expense > 0 ? (Brush)expBrush : BrushFromHex("#E2E8F0"),
                    RadiusX = 4,
                    RadiusY = 4,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(expBar, centerX + barGap / 2.0);
                Canvas.SetTop(expBar, chartTop + chartHeight - expHeight);
                IncomeTrendCanvas.Children.Add(expBar);

                double tallerHeight = Math.Max(incHeight, expHeight);
                string topLabel = item.Income > 0
                    ? FormatCompactValue(item.Income)
                    : (item.Expense > 0 ? FormatCompactValue(-item.Expense) : string.Empty);

                if (!string.IsNullOrEmpty(topLabel))
                {
                    TextBlock topValText = new TextBlock
                    {
                        Text = topLabel,
                        FontSize = 10,
                        FontWeight = isSelectedMonth ? FontWeights.Bold : FontWeights.SemiBold,
                        Foreground = BrushFromHex(isSelectedMonth ? "#1D4ED8" : (item.Income > 0 ? "#64748B" : "#DC2626")),
                        Width = slotWidth,
                        TextAlignment = TextAlignment.Center,
                        IsHitTestVisible = false
                    };
                    Canvas.SetLeft(topValText, slotLeft);
                    Canvas.SetTop(topValText, Math.Max(2, chartTop + chartHeight - tallerHeight - 16));
                    IncomeTrendCanvas.Children.Add(topValText);
                }

                TextBlock dateText = new TextBlock
                {
                    Text = $"{item.Month:00}/{item.Year % 100:00}",
                    FontSize = 11,
                    FontWeight = isSelectedMonth ? FontWeights.Bold : FontWeights.Medium,
                    Foreground = BrushFromHex(isSelectedMonth ? "#1D4ED8" : "#64748B"),
                    Width = slotWidth,
                    TextAlignment = TextAlignment.Center,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(dateText, slotLeft);
                Canvas.SetTop(dateText, chartTop + chartHeight + 8);
                IncomeTrendCanvas.Children.Add(dateText);

                double clampedNet = Math.Clamp((double)item.Net, 0, maxVal);
                double netY = chartTop + chartHeight - (clampedNet / maxVal) * chartHeight;
                netPoints.Add(new Point(centerX, netY));
            }

            if (netPoints.Count >= 2)
            {
                Path netCurve = new Path
                {
                    Data = CreateSmoothSplineGeometry(netPoints, isClosedArea: false, 0, minY: chartTop, maxY: chartTop + chartHeight),
                    Stroke = BrushFromHex("#3B82F6"),
                    StrokeThickness = 2.2,
                    IsHitTestVisible = false
                };
                IncomeTrendCanvas.Children.Add(netCurve);

                foreach (var pt in netPoints)
                {
                    Ellipse dot = new Ellipse
                    {
                        Width = 6,
                        Height = 6,
                        Fill = Brushes.White,
                        Stroke = BrushFromHex("#3B82F6"),
                        StrokeThickness = 2,
                        IsHitTestVisible = false
                    };
                    Canvas.SetLeft(dot, pt.X - 3);
                    Canvas.SetTop(dot, pt.Y - 3);
                    IncomeTrendCanvas.Children.Add(dot);
                }
            }
        }

        // ==========================================
        // VÝVOJ CELKOVÉHO ZŮSTATKU V ČASE (SPLINE AREA CHART + CROSSHAIR INSPEKTOR)
        // ==========================================
        private void UpdateBalanceChart()
        {
            if (BalanceTrendCanvas == null || CurrencyComboBox == null || CurrencyComboBox.SelectedItem == null || !IsLoaded) return;
            BalanceTrendCanvas.Children.Clear();
            _balancePoints.Clear();

            var targetCurrency = CurrencyComboBox.SelectedItem as Currency;
            if (targetCurrency == null) return;
            decimal targetRate = targetCurrency.ExchangeRate != 0 ? targetCurrency.ExchangeRate : 1m;

            var accountsToProcess = new List<Account>();
            if (BalanceAccountFilter.SelectedIndex <= 0)
                accountsToProcess = _cachedAccounts;
            else
            {
                string accName = BalanceAccountFilter.SelectedItem?.ToString() ?? "";
                var acc = _cachedAccounts.FirstOrDefault(a => a.Name == accName);
                if (acc != null) accountsToProcess.Add(acc);
            }
            if (!accountsToProcess.Any()) return;

            DateTime endDate = DateTime.Now.Date;
            DateTime startDate = endDate.AddDays(-30);

            if (BalanceRangeFilter.SelectedIndex == 1)
            {
                // Vybraný rok (podle horního YearComboBox)
                int selYear = YearComboBox.SelectedItem is int sy ? sy : DateTime.Now.Year;
                startDate = new DateTime(selYear, 1, 1);
                DateTime yearEnd = new DateTime(selYear, 12, 31);

                if (selYear < DateTime.Now.Year)
                {
                    endDate = yearEnd;
                }
                else if (selYear == DateTime.Now.Year)
                {
                    DateTime latestInYear = _allTransactions
                        .Where(t => t.Date.Year == selYear)
                        .Select(t => t.Date.Date)
                        .DefaultIfEmpty(DateTime.MinValue)
                        .Max();
                    endDate = latestInYear > DateTime.Now.Date ? latestInYear : DateTime.Now.Date;
                    if (endDate <= startDate) endDate = startDate.AddDays(1);
                }
                else
                {
                    endDate = yearEnd;
                }
            }
            else if (BalanceRangeFilter.SelectedIndex == 2)
            {
                startDate = _allTransactions.Any() ? _allTransactions.Min(t => t.Date.Date) : endDate.AddDays(-30);
                if (_allTransactions.Any())
                {
                    DateTime latestAny = _allTransactions.Max(t => t.Date.Date);
                    if (latestAny > endDate) endDate = latestAny;
                }
            }

            BalanceChangeSubText.Text = $"Průběžný vývoj zůstatku ({startDate:dd. MM. yyyy} – {endDate:dd. MM. yyyy})";

            decimal runningBalance = 0;
            foreach (var acc in accountsToProcess)
            {
                var accCurrency = _currencies.FirstOrDefault(c => c.Code == acc.Currency);
                decimal rateToMain = (accCurrency != null && accCurrency.ExchangeRate != 0) ? accCurrency.ExchangeRate : 1m;

                decimal sumPreTx = _allTransactions
                    .Where(t => t.AccountId == acc.Id && t.Date.Date < startDate)
                    .Sum(t => t.Amount);

                runningBalance += ((acc.InitialBalance + sumPreTx) * rateToMain) / targetRate;
            }

            var rawData = new List<(DateTime Date, decimal Balance)>();
            DateTime current = startDate;

            while (current <= endDate)
            {
                DateTime next = current.AddDays(1);
                if (BalanceGranularityFilter.SelectedIndex == 1) next = current.AddDays(7);
                else if (BalanceGranularityFilter.SelectedIndex == 2) next = current.AddMonths(1);
                if (next > endDate && current < endDate) next = endDate.AddDays(1);

                decimal periodSum = 0;
                foreach (var acc in accountsToProcess)
                {
                    var accCurrency = _currencies.FirstOrDefault(c => c.Code == acc.Currency);
                    decimal rateToMain = (accCurrency != null && accCurrency.ExchangeRate != 0) ? accCurrency.ExchangeRate : 1m;

                    decimal txSum = _allTransactions
                        .Where(t => t.AccountId == acc.Id && t.Date.Date >= current && t.Date.Date < next)
                        .Sum(t => t.Amount);

                    periodSum += (txSum * rateToMain) / targetRate;
                }

                runningBalance += periodSum;
                rawData.Add((current, runningBalance));
                current = next;
            }

            if (rawData.Count < 2) return;

            decimal startBal = rawData.First().Balance;
            decimal endBal = rawData.Last().Balance;
            decimal minBal = rawData.Min(d => d.Balance);
            decimal maxBal = rawData.Max(d => d.Balance);
            decimal totalDelta = endBal - startBal;

            BalanceStartStatText.Text = $"{startBal:N2} {targetCurrency.Code}";
            BalanceMinStatText.Text = $"{minBal:N2} {targetCurrency.Code}";
            BalanceMaxStatText.Text = $"{maxBal:N2} {targetCurrency.Code}";
            BalanceEndStatText.Text = $"{endBal:N2} {targetCurrency.Code} ({(totalDelta >= 0 ? "+" : "")}{totalDelta:N0})";
            BalanceEndStatText.Foreground = BrushFromHex(totalDelta >= 0 ? "#2563EB" : "#DC2626");

            double totalWidth = BalanceTrendCanvas.ActualWidth > 100 ? BalanceTrendCanvas.ActualWidth : 840;
            double totalHeight = BalanceTrendCanvas.ActualHeight > 80 ? BalanceTrendCanvas.ActualHeight : 260;

            double leftPad = 95;
            double rightPad = 16;
            double topPad = 14;
            double bottomPad = 10;

            double plotWidth = Math.Max(100, totalWidth - leftPad - rightPad);
            double plotHeight = Math.Max(80, totalHeight - topPad - bottomPad);

            double minB = (double)minBal;
            double maxB = (double)maxBal;
            if (Math.Abs(maxB - minB) < 0.01) { minB -= 100; maxB += 100; }

            double paddingRange = (maxB - minB) * 0.12;
            double lowerBound = minB - paddingRange;
            double upperBound = maxB + paddingRange;
            double range = upperBound - lowerBound;
            if (range <= 0) range = 1;

            int gridSteps = 4;
            for (int i = 0; i <= gridSteps; i++)
            {
                double gridY = topPad + (plotHeight / gridSteps) * i;
                decimal gridVal = (decimal)(upperBound - (range / gridSteps) * i);

                Line gridLine = new Line
                {
                    X1 = leftPad,
                    Y1 = gridY,
                    X2 = leftPad + plotWidth,
                    Y2 = gridY,
                    Stroke = BrushFromHex(i == gridSteps ? "#CBD5E1" : "#E2E8F0"),
                    StrokeThickness = 1,
                    StrokeDashArray = i == gridSteps ? null : new DoubleCollection(new double[] { 4, 4 })
                };
                BalanceTrendCanvas.Children.Add(gridLine);

                TextBlock lbl = new TextBlock
                {
                    Text = $"{gridVal:N0} {targetCurrency.Code}",
                    FontSize = 11,
                    FontWeight = FontWeights.Medium,
                    Foreground = BrushFromHex("#64748B"),
                    Width = leftPad - 12,
                    TextAlignment = TextAlignment.Right
                };
                Canvas.SetLeft(lbl, 0);
                Canvas.SetTop(lbl, gridY - 8);
                BalanceTrendCanvas.Children.Add(lbl);
            }

            var splinePoints = new List<Point>();
            for (int i = 0; i < rawData.Count; i++)
            {
                double x = leftPad + (plotWidth / (rawData.Count - 1)) * i;
                double y = topPad + plotHeight - (((double)rawData[i].Balance - lowerBound) / range * plotHeight);
                Point pt = new Point(x, y);
                splinePoints.Add(pt);

                decimal prevBal = i > 0 ? rawData[i - 1].Balance : rawData[i].Balance;
                _balancePoints.Add(new BalanceDataPoint
                {
                    CanvasPoint = pt,
                    Date = rawData[i].Date,
                    Balance = rawData[i].Balance,
                    DeltaFromPrevious = rawData[i].Balance - prevBal,
                    CurrencyCode = targetCurrency.Code
                });
            }

            Path areaPath = new Path
            {
                Data = CreateSmoothSplineGeometry(splinePoints, isClosedArea: true, topPad + plotHeight),
                Fill = new LinearGradientBrush(
                    new GradientStopCollection
                    {
                        new GradientStop((Color)ColorConverter.ConvertFromString("#553B82F6"), 0.0),
                        new GradientStop((Color)ColorConverter.ConvertFromString("#183B82F6"), 0.65),
                        new GradientStop((Color)ColorConverter.ConvertFromString("#003B82F6"), 1.0)
                    },
                    new Point(0, 0), new Point(0, 1)),
                IsHitTestVisible = false
            };
            BalanceTrendCanvas.Children.Add(areaPath);

            Path splineLine = new Path
            {
                Data = CreateSmoothSplineGeometry(splinePoints, isClosedArea: false, 0),
                Stroke = BrushFromHex("#2563EB"),
                StrokeThickness = 3,
                IsHitTestVisible = false
            };
            BalanceTrendCanvas.Children.Add(splineLine);

            int markerStep = Math.Max(1, rawData.Count / 32);
            for (int i = 0; i < _balancePoints.Count; i += markerStep)
            {
                var bp = _balancePoints[i];
                Ellipse dot = new Ellipse
                {
                    Width = 6,
                    Height = 6,
                    Fill = Brushes.White,
                    Stroke = BrushFromHex("#2563EB"),
                    StrokeThickness = 2,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(dot, bp.CanvasPoint.X - 3);
                Canvas.SetTop(dot, bp.CanvasPoint.Y - 3);
                BalanceTrendCanvas.Children.Add(dot);
            }

            int xLabelCount = Math.Min(6, rawData.Count);
            for (int k = 0; k < xLabelCount; k++)
            {
                int idx = (int)Math.Round(k * (rawData.Count - 1) / (double)Math.Max(1, xLabelCount - 1));
                var bp = _balancePoints[idx];

                TextBlock xLbl = new TextBlock
                {
                    Text = bp.Date.ToString("dd. MM. yyyy"),
                    Foreground = BrushFromHex("#64748B"),
                    FontSize = 11,
                    FontWeight = FontWeights.Medium
                };

                double offset = k == 0 ? 0 : (k == xLabelCount - 1 ? -68 : -34);
                Canvas.SetLeft(xLbl, bp.CanvasPoint.X + offset);
                Canvas.SetTop(xLbl, topPad + plotHeight + 8);
                BalanceTrendCanvas.Children.Add(xLbl);
            }

            InitBalanceHoverElements(topPad, topPad + plotHeight);
        }

        private void InitBalanceHoverElements(double topY, double bottomY)
        {
            _hoverVerticalLine = new Line
            {
                Y1 = topY,
                Y2 = bottomY,
                Stroke = BrushFromHex("#94A3B8"),
                StrokeThickness = 1.5,
                StrokeDashArray = new DoubleCollection(new double[] { 3, 3 }),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            BalanceTrendCanvas.Children.Add(_hoverVerticalLine);

            _hoverOuterMarker = new Ellipse
            {
                Width = 16,
                Height = 16,
                Fill = BrushFromHex("#333B82F6"),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            BalanceTrendCanvas.Children.Add(_hoverOuterMarker);

            _hoverInnerMarker = new Ellipse
            {
                Width = 9,
                Height = 9,
                Fill = BrushFromHex("#2563EB"),
                Stroke = Brushes.White,
                StrokeThickness = 2,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            BalanceTrendCanvas.Children.Add(_hoverInnerMarker);

            StackPanel tooltipStack = new StackPanel();
            _hoverDateText = new TextBlock
            {
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushFromHex("#94A3B8")
            };
            _hoverAmountText = new TextBlock
            {
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                Margin = new Thickness(0, 2, 0, 2)
            };
            _hoverDeltaText = new TextBlock
            {
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushFromHex("#38BDF8")
            };

            tooltipStack.Children.Add(_hoverDateText);
            tooltipStack.Children.Add(_hoverAmountText);
            tooltipStack.Children.Add(_hoverDeltaText);

            _hoverTooltipCard = new Border
            {
                Background = BrushFromHex("#0F172A"),
                BorderBrush = BrushFromHex("#334155"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 8, 12, 8),
                Child = tooltipStack,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 3, Opacity = 0.25, Color = Colors.Black }
            };
            BalanceTrendCanvas.Children.Add(_hoverTooltipCard);
        }

        private void BalanceTrendCanvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (_balancePoints.Count == 0 || _hoverVerticalLine == null || _hoverOuterMarker == null || _hoverInnerMarker == null || _hoverTooltipCard == null)
                return;

            Point mousePos = e.GetPosition(BalanceTrendCanvas);

            BalanceDataPoint nearest = _balancePoints
                .OrderBy(p => Math.Abs(p.CanvasPoint.X - mousePos.X))
                .First();

            _hoverVerticalLine.X1 = nearest.CanvasPoint.X;
            _hoverVerticalLine.X2 = nearest.CanvasPoint.X;
            _hoverVerticalLine.Visibility = Visibility.Visible;

            Canvas.SetLeft(_hoverOuterMarker, nearest.CanvasPoint.X - 8);
            Canvas.SetTop(_hoverOuterMarker, nearest.CanvasPoint.Y - 8);
            _hoverOuterMarker.Visibility = Visibility.Visible;

            Canvas.SetLeft(_hoverInnerMarker, nearest.CanvasPoint.X - 4.5);
            Canvas.SetTop(_hoverInnerMarker, nearest.CanvasPoint.Y - 4.5);
            _hoverInnerMarker.Visibility = Visibility.Visible;

            _hoverDateText!.Text = nearest.Date.ToString("dddd dd. MM. yyyy");
            _hoverAmountText!.Text = $"{nearest.Balance:N2} {nearest.CurrencyCode}";

            if (nearest.DeltaFromPrevious == 0)
            {
                _hoverDeltaText!.Text = "Beze změny oproti předchozímu bodu";
                _hoverDeltaText.Foreground = BrushFromHex("#94A3B8");
            }
            else
            {
                string sign = nearest.DeltaFromPrevious > 0 ? "+" : "";
                _hoverDeltaText!.Text = $"Změna: {sign}{nearest.DeltaFromPrevious:N2} {nearest.CurrencyCode}";
                _hoverDeltaText.Foreground = BrushFromHex(nearest.DeltaFromPrevious > 0 ? "#34D399" : "#F87171");
            }

            _hoverTooltipCard.Visibility = Visibility.Visible;
            _hoverTooltipCard.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double cardWidth = _hoverTooltipCard.DesiredSize.Width > 0 ? _hoverTooltipCard.DesiredSize.Width : 165;
            double cardHeight = _hoverTooltipCard.DesiredSize.Height > 0 ? _hoverTooltipCard.DesiredSize.Height : 68;

            double cardX = nearest.CanvasPoint.X + 14;
            if (cardX + cardWidth > BalanceTrendCanvas.ActualWidth - 10)
                cardX = nearest.CanvasPoint.X - cardWidth - 14;

            double cardY = Math.Clamp(nearest.CanvasPoint.Y - cardHeight / 2.0, 6, Math.Max(6, BalanceTrendCanvas.ActualHeight - cardHeight - 10));

            Canvas.SetLeft(_hoverTooltipCard, cardX);
            Canvas.SetTop(_hoverTooltipCard, cardY);
        }

        private void BalanceTrendCanvas_MouseLeave(object sender, MouseEventArgs e)
        {
            if (_hoverVerticalLine != null) _hoverVerticalLine.Visibility = Visibility.Collapsed;
            if (_hoverOuterMarker != null) _hoverOuterMarker.Visibility = Visibility.Collapsed;
            if (_hoverInnerMarker != null) _hoverInnerMarker.Visibility = Visibility.Collapsed;
            if (_hoverTooltipCard != null) _hoverTooltipCard.Visibility = Visibility.Collapsed;
        }

        // ==========================================
        // POMOCNÉ METODY PRO VYHLAZENÉ KŘIVKY A BARVY
        // ==========================================
        private static PathGeometry CreateSmoothSplineGeometry(
            List<Point> points, bool isClosedArea, double baselineY,
            double? minY = null, double? maxY = null)
        {
            PathGeometry geometry = new PathGeometry();
            if (points == null || points.Count == 0) return geometry;

            PathFigure figure = new PathFigure
            {
                StartPoint = points[0],
                IsClosed = isClosedArea
            };

            if (points.Count == 1)
            {
                figure.Segments.Add(new LineSegment(points[0], true));
            }
            else
            {
                double tension = 0.22;
                for (int i = 0; i < points.Count - 1; i++)
                {
                    Point p0 = i == 0 ? points[0] : points[i - 1];
                    Point p1 = points[i];
                    Point p2 = points[i + 1];
                    Point p3 = (i + 2 < points.Count) ? points[i + 2] : p2;

                    double cp1Y = p1.Y + (p2.Y - p0.Y) * tension;
                    double cp2Y = p2.Y - (p3.Y - p1.Y) * tension;

                    if (minY.HasValue && maxY.HasValue)
                    {
                        cp1Y = Math.Clamp(cp1Y, minY.Value, maxY.Value);
                        cp2Y = Math.Clamp(cp2Y, minY.Value, maxY.Value);
                    }

                    Point cp1 = new Point(p1.X + (p2.X - p0.X) * tension, cp1Y);
                    Point cp2 = new Point(p2.X - (p3.X - p1.X) * tension, cp2Y);

                    figure.Segments.Add(new BezierSegment(cp1, cp2, p2, true));
                }
            }

            if (isClosedArea && points.Count >= 2)
            {
                figure.Segments.Add(new LineSegment(new Point(points.Last().X, baselineY), false));
                figure.Segments.Add(new LineSegment(new Point(points.First().X, baselineY), false));
            }

            geometry.Figures.Add(figure);
            return geometry;
        }

        private static SolidColorBrush BrushFromHex(string hex)
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }
    }

    public class MonthOption
    {
        public int Number { get; set; }
        public string Name { get; set; } = string.Empty;
        public override string ToString() => Name;
    }

    public class ChartTransactionItem
    {
        public Category? Category { get; set; }
        public TransactionType Type { get; set; }
        public decimal ConvertedAmount { get; set; }
    }

    public class CategoryChartItem
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public decimal MonthlyAverage { get; set; }
        public int Count { get; set; }
    }

    public class BalanceDataPoint
    {
        public Point CanvasPoint { get; set; }
        public DateTime Date { get; set; }
        public decimal Balance { get; set; }
        public decimal DeltaFromPrevious { get; set; }
        public string CurrencyCode { get; set; } = "CZK";
    }
}
