"""Offline reference arithmetic for example.json. Run directly with Python 3."""
import json
import unittest
from fractions import Fraction
from pathlib import Path


def closing_value(cash, shares, close):
    if shares == 0:
        return cash
    if close is None:
        return None
    return cash + shares * Fraction(close)


def daily_factor(previous, closing, deposit, withdrawal):
    if previous is None or closing is None or previous + deposit <= 0:
        return None
    return Fraction(closing + withdrawal, previous + deposit)


def index_factor(opening, current):
    if opening is None or current is None or opening <= 0:
        return None
    return Fraction(current, opening)


class PerformanceExample(unittest.TestCase):
    def test_daily_values_and_common_period_returns(self):
        data = json.loads(Path(__file__).with_name("example.json").read_text(encoding="utf-8"))
        opening = data["opening"]
        cash, shares = Fraction(opening["cash"]), Fraction(opening["shares"])
        previous = closing_value(cash, shares, opening["close"])
        self.assertEqual(previous, 1000)
        base_index = Fraction(opening["index"])
        linked = Fraction(1)
        for row in data["sessions"]:
            with self.subTest(date=row["date"]):
                deposit = Fraction(row.get("deposit", "0"))
                withdrawal = Fraction(row.get("withdrawal", "0"))
                cash += deposit + Fraction(row.get("dividendNet", "0"))
                if "split" in row:
                    split = row["split"]
                    shares *= Fraction(split["new"], split["old"])
                if "trade" in row:
                    trade = row["trade"]
                    units = Fraction(trade["shares"]) * {"Buy": 1, "Sell": -1}[trade["side"]]
                    shares += units
                    cash -= units * Fraction(trade["price"]) + Fraction(trade["fee"])
                cash -= withdrawal
                value = closing_value(cash, shares, row["close"])
                factor = daily_factor(previous, value, deposit, withdrawal)
                linked *= factor
                benchmark = index_factor(base_index, Fraction(row["index"]))
                actual = dict(shares=shares, cash=cash, value=value, dayPercent=100 * (factor - 1),
                              portfolioPercent=100 * (linked - 1), indexPercent=100 * (benchmark - 1),
                              spreadPp=100 * (linked - benchmark))
                self.assertEqual(actual, {k: Fraction(v) for k, v in row["expected"].items()})
                previous = value

    def test_external_flows_leave_flat_investments_flat(self):
        self.assertEqual(daily_factor(100, 130, 50, 20), 1)
        self.assertEqual(daily_factor(100, 0, 0, 100), 1)
        self.assertEqual(daily_factor(100, 0, 0, 0), 0)

    def test_missing_inputs_are_distinct_from_zero(self):
        self.assertIsNone(closing_value(100, 1, None))
        self.assertEqual(closing_value(100, 0, None), 100)
        self.assertIsNone(daily_factor(None, 50, 0, 0))
        self.assertIsNone(daily_factor(0, 0, 0, 0))
        self.assertIsNone(daily_factor(100, None, 0, 0))
        self.assertIsNone(index_factor(100, None))
        self.assertIsNone(index_factor(0, 100))


if __name__ == "__main__":
    unittest.main(verbosity=2)
