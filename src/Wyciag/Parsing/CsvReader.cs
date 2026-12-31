using System.Globalization;

namespace Wyciag.Parsing;

internal sealed class CsvReader(Import import, CsvProfile profile, ReadOnlyMemory<char> text)
{
    private readonly CsvRows _rows = new(import, text, profile.Separator);
    private readonly List<StatementBuilder> _groups = [];
    private readonly Dictionary<(string? Account, string Currency), StatementBuilder> _byAccount = [];
    private int _date, _status, _valueDate, _amount = -1, _credit, _debit, _currency = -1, _account = -1, _balance;
    private int _description, _counterparty, _otherAccount, _reference, _bankReference, _code;
    private string? _fixedCurrency, _fixedAccount;
    private StatementBuilder? _lastGroup;

    internal bool Read()
    {
        if (!ValidProfile()) return InvalidProfile();
        if (!_rows.Next(0)) return false;
        int columns = _rows.Count;
        if (!Bind(columns)) return false;
        while (_rows.Next(import.EntryCount + 1))
        {
            if (_rows.Count != columns)
                return import.Fail(IssueCode.Malformed, _rows.Location(0), "csv", "The row width differs from the header.");
            if (!ReadEntry()) return false;
        }
        if (import.Error is not null) return false;
        foreach (var group in _groups)
        {
            if (profile.Order == CsvOrder.NewestFirst) group.Entries.Reverse();
            var check = Reconciliation.Unverified;
            if (_balance >= 0)
            {
                var first = group.Entries[0];
                var last = group.Entries[^1];
                group.Opening = new(first.BalanceAfter!.Value - first.Amount, null, first.Source);
                group.Closing = new(last.BalanceAfter!.Value, last.BookingDate, last.Source);
                check = Reconciliation.RunningBalances;
            }
            if (!import.Finish(group, StatementFormat.Csv, check)) return false;
        }
        return true;
    }

    private bool ValidProfile() =>
        profile.Separator is ',' or ';' or '\t' or '|' &&
        profile.DecimalSeparator is '.' or ',' &&
        profile.GroupSeparator is null or '.' or ',' or ' ' or '\u00A0' or '\u202F' or '\'' &&
        profile.GroupSeparator != profile.DecimalSeparator &&
        profile.DateFormat is "yyyy-MM-dd" or "yyyyMMdd" or "dd.MM.yyyy" or "dd/MM/yyyy" or "MM/dd/yyyy"
            or "yyyy-MM-dd HH:mm:ss" or "yyyy-MM-ddTHH:mm:ss" or "dd.MM.yyyy HH:mm:ss" &&
        Enum.IsDefined(profile.Order) && !string.IsNullOrWhiteSpace(profile.BookingDate) &&
        profile.Currency is not null && profile.Amount is not null && (profile.Status?.IsValid() ?? true);

    private bool InvalidProfile() => import.Fail(IssueCode.InvalidOptions, default, "csv", "The CSV mapping is invalid or maps one column twice.");

    private bool Bind(int columns)
    {
        var headers = new Dictionary<string, int>(columns, StringComparer.OrdinalIgnoreCase);
        var used = new bool[columns];
        for (int i = 0; i < columns; i++)
        {
            string name = _rows.Value(i).Trim().ToString();
            if (name.Length == 0) return import.Missing(_rows.Location(i), "header");
            if (!headers.TryAdd(name, i)) return import.Duplicate(_rows.Location(i), "header");
        }

        _date = Column(profile.BookingDate, "bookingDate");
        _valueDate = Column(profile.ValueDate, "valueDate");
        _status = Column(profile.Status?.Column, "status");
        if (profile.Amount is CsvAmount.One one)
        {
            if (string.IsNullOrWhiteSpace(one.Column)) return InvalidProfile();
            _amount = Column(one.Column, "amount");
        }
        else if (profile.Amount is CsvAmount.Pair pair)
        {
            if (string.IsNullOrWhiteSpace(pair.Credit) || string.IsNullOrWhiteSpace(pair.Debit)) return InvalidProfile();
            _credit = Column(pair.Credit, "credit");
            _debit = Column(pair.Debit, "debit");
        }
        else return InvalidProfile();

        if (profile.Currency is CsvValue.FromColumn currency)
        {
            if (string.IsNullOrWhiteSpace(currency.Name)) return InvalidProfile();
            _currency = Column(currency.Name, "currency");
        }
        else if (profile.Currency is CsvValue.Constant c && Fields.IsCurrency(c.Value)) _fixedCurrency = c.Value;
        else return InvalidProfile();

        if (profile.Account is CsvValue.FromColumn account)
        {
            if (string.IsNullOrWhiteSpace(account.Name)) return InvalidProfile();
            _account = Column(account.Name, "account");
        }
        else if (profile.Account is CsvValue.Constant a)
        {
            if (string.IsNullOrWhiteSpace(a.Value) || a.Value.Length > import.Options.MaxFieldChars) return InvalidProfile();
            _fixedAccount = a.Value;
        }

        _balance = Column(profile.BalanceAfter, "balance");
        _description = Column(profile.Description, "description");
        _counterparty = Column(profile.Counterparty, "counterparty");
        _otherAccount = Column(profile.CounterpartyAccount, "counterpartyAccount");
        _reference = Column(profile.Reference, "reference");
        _bankReference = Column(profile.BankReference, "bankReference");
        _code = Column(profile.TransactionCode, "transactionCode");
        if (profile.RejectUnmappedColumns)
        {
            int unmapped = Array.IndexOf(used, false);
            if (unmapped >= 0)
                return import.Fail(IssueCode.Unsupported, _rows.Location(unmapped), "header", "A column is not part of this CSV mapping.");
        }
        return import.Error is null;

        int Column(string? name, string field)
        {
            if (name is null) return -1;
            if (!headers.TryGetValue(name.Trim(), out int index))
            {
                import.Missing(_rows.Location(0), field);
                return -1;
            }
            if (used[index]) InvalidProfile();
            used[index] = true;
            return index;
        }
    }

    private bool ReadEntry()
    {
        var source = _rows.Location(0);
        if (!import.StartEntry(source)) return false;
        if (_status >= 0 && !profile.Status!.Accepts(_rows.Value(_status).Trim()))
            return import.Fail(IssueCode.Unsupported, _rows.Location(_status), "status", "The row is outside the configured set of booked statuses.");
        if (!TryDate(_date, out var bookingDate)) return import.InvalidDate(_rows.Location(_date), "bookingDate");
        DateOnly? valueDate = null;
        if (_valueDate >= 0 && !_rows.Value(_valueDate).Trim().IsEmpty)
        {
            if (!TryDate(_valueDate, out var date)) return import.InvalidDate(_rows.Location(_valueDate), "valueDate");
            valueDate = date;
        }
        if (!TryAmount(out var amount, out var direction)) return false;
        decimal? balance = null;
        if (_balance >= 0)
        {
            if (!TryNumber(_balance, true, out var parsed)) return import.InvalidAmount(_rows.Location(_balance), "balance");
            balance = parsed;
        }

        var currency = _currency < 0 ? _fixedCurrency.AsSpan() : _rows.Value(_currency).Trim();
        var account = _account < 0 ? _fixedAccount.AsSpan() : _rows.Value(_account).Trim();
        var group = _lastGroup;
        if (group is null || !currency.SequenceEqual(group.Currency) || !account.SequenceEqual(group.Account))
        {
            if (_currency >= 0 && !Fields.IsCurrency(currency)) return import.InvalidCurrency(_rows.Location(_currency), "currency");
            if (_account >= 0 && account.IsEmpty) return import.Missing(_rows.Location(_account), "account");

            string code = _fixedCurrency ?? currency.ToString();
            string? id = _account < 0 ? _fixedAccount : account.ToString();
            if (!_byAccount.TryGetValue((id, code), out group))
            {
                if (!import.CanStart(source, _groups.Count)) return false;
                group = new StatementBuilder(source) { Account = id, Currency = code };
                _byAccount.Add((id, code), group);
                _groups.Add(group);
            }
            _lastGroup = group;
        }
        if (group.Entries.Count != 0)
        {
            var previous = group.Entries[^1].BookingDate;
            if (profile.Order == CsvOrder.OldestFirst ? bookingDate < previous : bookingDate > previous)
                return import.InvalidDate(_rows.Location(_date), "bookingDate");
        }

        group.Entries.Add(new Entry
        {
            Source = source,
            Amount = amount,
            Direction = direction,
            BookingDate = bookingDate,
            ValueDate = valueDate,
            Currency = group.Currency,
            BalanceAfter = balance,
            Description = Text(_description),
            Counterparty = Text(_counterparty),
            CounterpartyAccount = Text(_otherAccount),
            Reference = Text(_reference),
            BankReference = Text(_bankReference),
            TransactionCode = Text(_code)
        });
        return true;
    }

    private bool TryDate(int index, out DateOnly date)
    {
        var value = _rows.Value(index).Trim();
        date = default;
        switch (profile.DateFormat)
        {
            case "yyyy-MM-dd": return Fields.IsoDate(value, out date);
            case "yyyyMMdd": return value.Length == 8 && Fields.Calendar(value, 0, 4, 6, out date);
            case "dd.MM.yyyy": return value.Length == 10 && value[2] == '.' && value[5] == '.' && Fields.Calendar(value, 6, 3, 0, out date);
            case "dd/MM/yyyy": return value.Length == 10 && value[2] == '/' && value[5] == '/' && Fields.Calendar(value, 6, 3, 0, out date);
            case "MM/dd/yyyy": return value.Length == 10 && value[2] == '/' && value[5] == '/' && Fields.Calendar(value, 6, 0, 3, out date);
        }
        bool ok = DateTime.TryParseExact(value, profile.DateFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var dt);
        date = DateOnly.FromDateTime(dt);
        return ok;
    }

    private bool TryAmount(out decimal amount, out Direction direction)
    {
        direction = Direction.Credit;
        if (_amount >= 0)
        {
            var value = _rows.Value(_amount).Trim();
            if (!Fields.Money(value, out amount, profile.DecimalSeparator, profile.GroupSeparator, signed: true))
                return import.InvalidAmount(_rows.Location(_amount), "amount");
            if (value[0] == '-') direction = Direction.Debit;
            return true;
        }

        amount = 0;
        bool hasCredit = !_rows.Value(_credit).Trim().IsEmpty;
        bool hasDebit = !_rows.Value(_debit).Trim().IsEmpty;
        decimal credit = 0, debit = 0;
        if (hasCredit && !TryNumber(_credit, false, out credit)) return import.InvalidAmount(_rows.Location(_credit), "credit");
        if (hasDebit && !TryNumber(_debit, false, out debit)) return import.InvalidAmount(_rows.Location(_debit), "debit");
        if ((!hasCredit && !hasDebit) || (hasCredit && hasDebit && (credit == 0) == (debit == 0)))
            return import.InvalidAmount(_rows.Location(_credit), "credit/debit");
        direction = debit > 0 || !hasCredit ? Direction.Debit : Direction.Credit;
        amount = credit - debit;
        return true;
    }

    private bool TryNumber(int index, bool signed, out decimal amount) =>
        Fields.Money(_rows.Value(index).Trim(), out amount, profile.DecimalSeparator, profile.GroupSeparator, signed);

    private string? Text(int index)
    {
        if (index < 0) return null;
        var span = _rows.Value(index);
        return span.IsWhiteSpace() ? null : span.ToString();
    }
}
