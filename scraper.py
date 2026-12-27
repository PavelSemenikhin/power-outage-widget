"""Hourly power outage schedule for Cherkasy, queue 3.1.

The Cherkasyoblenergo website is backed by a JSON API. Every evening the
company publishes a news post with the schedule for the next day, titled
"Hourly outage schedule for <day> <month>" in Ukrainian. This script finds
the posts for today and tomorrow, extracts the queue and writes:

    data/3.1.json   full data
    data/3.1.txt    flat key=value file read by the desktop widget
"""

import html
import json
import re
import sys
import time
import urllib.request
from datetime import date, datetime, timedelta
from pathlib import Path
from zoneinfo import ZoneInfo

API_URL = "https://www.cherkasyoblenergo.com/api/v1/posts"
POST_URL = "https://www.cherkasyoblenergo.com/media/{slug}?lang=uk"
USER_AGENT = "power-outage-widget (+https://github.com/PavelSemenikhin/power-outage-widget)"
QUEUE = "3.1"
DATA_DIR = Path(__file__).parent / "data"
TIMEZONE = ZoneInfo("Europe/Kyiv")

# Genitive month names as they appear in post titles
MONTHS = {
    "січня": 1, "лютого": 2, "березня": 3, "квітня": 4,
    "травня": 5, "червня": 6, "липня": 7, "серпня": 8,
    "вересня": 9, "жовтня": 10, "листопада": 11, "грудня": 12,
}
TITLE = re.compile(r"графік погодинних відключень.*?\bна\s+(\d{1,2})\s+(\w+)", re.IGNORECASE)
QUEUE_LABEL = re.compile(r"(?<![\d.:])([1-6]\.[12])(?![\d.])")
INTERVAL = re.compile(r"(\d{1,2})\s*:\s*(\d{2})\s*[-–—]\s*(\d{1,2})\s*:\s*(\d{2})")
CANCELLED = re.compile(r"не\s+(?:будуть\s+)?застосов|скасов", re.IGNORECASE)


class ScheduleFormatError(Exception):
    """The post does not look like any schedule layout we know."""


def fetch_json(url, retries=3):
    request = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
    for attempt in range(1, retries + 1):
        try:
            with urllib.request.urlopen(request, timeout=20) as response:
                return json.load(response)
        except OSError:
            if attempt == retries:
                raise
            time.sleep(5 * attempt)


def to_text(markup):
    """Post HTML to a single line of plain text."""
    text = html.unescape(re.sub(r"<[^>]+>", " ", markup))
    return " ".join(text.split())


def schedule_date(title, published_at):
    """The day a schedule post is for, or None for unrelated news."""
    match = TITLE.search(title)
    if not match:
        return None
    month = MONTHS.get(match.group(2).lower())
    if month is None:
        return None
    published = datetime.fromisoformat(published_at)
    # A schedule for 1 January is published on 31 December
    year = published.year + 1 if month == 1 and published.month == 12 else published.year
    return date(year, month, int(match.group(1)))


def parse_queue(markup, queue=QUEUE):
    """Outage intervals of one queue, e.g. [("06:00", "08:00")]. An empty list means no outages.

    On mild days the post lists only the queues that will be switched off.
    """
    text = to_text(markup)
    labels = list(QUEUE_LABEL.finditer(text))
    if not labels:
        if CANCELLED.search(text):
            return []
        raise ScheduleFormatError("no queue numbers and no cancellation notice")

    for label, following in zip(labels, labels[1:] + [None]):
        if label.group(1) == queue:
            segment = text[label.end():following.start() if following else len(text)]
            return [
                (f"{int(h1):02d}:{m1}", f"{int(h2):02d}:{m2}")
                for h1, m1, h2, m2 in INTERVAL.findall(segment)
            ]
    if not INTERVAL.search(text, labels[0].end()):
        raise ScheduleFormatError(f"queue {queue} is missing and no other queue has intervals")
    return []


def latest_posts(today):
    """Newest schedule post for today and for tomorrow, keyed by date."""
    posts = fetch_json(f"{API_URL}/category/news?lang=uk&page=0&size=20")["data"]["content"]
    wanted = {today, today + timedelta(days=1)}
    latest = {}
    for post in posts:
        day = schedule_date(post["title"], post["publishedAt"])
        if day in wanted and (day not in latest or post["publishedAt"] > latest[day]["publishedAt"]):
            latest[day] = post
    return latest


def build_days(today):
    days = []
    for day, post in sorted(latest_posts(today).items()):
        content = fetch_json(f"{API_URL}/{post['slug']}?lang=uk")["data"]["content"]
        days.append({
            "date": day.isoformat(),
            "outages": [list(interval) for interval in parse_queue(content)],
            "published": post["publishedAt"],
            "source": POST_URL.format(slug=post["slug"]),
        })
    return days


def to_flat(days):
    """Widget format: published=<time>, then <date>=<from-to,...> or <date>=none."""
    lines = [f"published={max(day['published'] for day in days)}"] if days else []
    for day in days:
        intervals = ",".join(f"{start}-{end}" for start, end in day["outages"])
        lines.append(f"{day['date']}={intervals or 'none'}")
    return "\n".join(lines) + "\n"


def main():
    days = build_days(datetime.now(TIMEZONE).date())

    DATA_DIR.mkdir(exist_ok=True)
    payload = {"queue": QUEUE, "region": "Cherkasy", "days": days}
    (DATA_DIR / f"{QUEUE}.json").write_text(json.dumps(payload, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    (DATA_DIR / f"{QUEUE}.txt").write_text(to_flat(days), encoding="utf-8")

    for day in days:
        print(day["date"], day["outages"] or "no outages")
    if not days:
        print("no schedule published for today or tomorrow")


if __name__ == "__main__":
    try:
        main()
    except (ScheduleFormatError, OSError, KeyError) as error:
        sys.exit(f"error: {error}")
