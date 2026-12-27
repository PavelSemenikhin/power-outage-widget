import unittest
from datetime import date
from pathlib import Path

import scraper

POST = (Path(__file__).parent / "fixtures" / "schedule-post.html").read_text(encoding="utf-8")


class ParseQueueTest(unittest.TestCase):
    def test_extracts_one_queue_from_a_real_post(self):
        self.assertEqual(
            scraper.parse_queue(POST, "3.1"),
            [("00:00", "02:00"), ("06:00", "08:00"), ("11:00", "13:00"), ("16:00", "20:00")],
        )

    def test_neighbouring_queues_stay_separate(self):
        self.assertEqual(scraper.parse_queue(POST, "3.2"), [("06:00", "09:00"), ("13:00", "15:00"), ("17:00", "21:00")])
        self.assertEqual(scraper.parse_queue(POST, "6.2"), [("08:00", "11:00"), ("14:00", "17:00"), ("21:00", "23:00")])

    def test_interval_until_midnight(self):
        self.assertEqual(scraper.parse_queue(POST, "1.1")[-1], ("21:00", "24:00"))

    def test_cancelled_schedule_has_no_outages(self):
        self.assertEqual(scraper.parse_queue("<p>21 грудня графіки погодинних відключень не застосовуватимуться.</p>", "3.1"), [])

    def test_unknown_layout_is_an_error(self):
        with self.assertRaises(scraper.ScheduleFormatError):
            scraper.parse_queue("<p>Шановні споживачі!</p>", "3.1")

    def test_unlisted_queue_has_no_outages(self):
        post = "<p>1.1&nbsp;<span>16</span>:00 - 18:00</p><p>2.1 18:00 - 20:00</p><p>5.1 16:00 - 18:00</p>"
        self.assertEqual(scraper.parse_queue(post, "3.1"), [])

    def test_queues_without_intervals_are_an_error(self):
        with self.assertRaises(scraper.ScheduleFormatError):
            scraper.parse_queue("<p>1.1, 2.1, 5.1</p>", "3.1")


class ScheduleDateTest(unittest.TestCase):
    def test_schedule_title(self):
        self.assertEqual(scraper.schedule_date("Графік погодинних відключень (ГПВ) на 21 грудня", "2026-12-20T20:16:00"), date(2026, 12, 21))

    def test_updated_schedule_title(self):
        self.assertEqual(scraper.schedule_date("Оновлений графік погодинних відключень (ГПВ) на 21 грудня", "2026-12-21T09:00:00"), date(2026, 12, 21))

    def test_schedule_for_next_year(self):
        self.assertEqual(scraper.schedule_date("Графік погодинних відключень (ГПВ) на 1 січня", "2026-12-31T20:00:00"), date(2027, 1, 1))

    def test_unrelated_news(self):
        self.assertIsNone(scraper.schedule_date("Для промисловості та бізнесу 21 грудня діятимуть графіки", "2026-12-20T18:32:00"))


class FlatFormatTest(unittest.TestCase):
    def test_widget_file(self):
        days = [
            {"date": "2026-12-21", "outages": [["00:00", "02:00"], ["06:00", "08:00"]], "published": "2026-12-20T20:16:00"},
            {"date": "2026-12-22", "outages": [], "published": "2026-12-21T20:05:00"},
        ]
        self.assertEqual(
            scraper.to_flat(days),
            "published=2026-12-21T20:05:00\n2026-12-21=00:00-02:00,06:00-08:00\n2026-12-22=none\n",
        )

    def test_nothing_published(self):
        self.assertEqual(scraper.to_flat([]), "\n")


if __name__ == "__main__":
    unittest.main()
