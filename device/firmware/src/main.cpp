// AI残量計（丸型LCD）。表示はアプリと同じ「使った割合」
// Arduino UNO + Waveshare 1.28inch LCD Module (GC9A01, 240x240) + 超音波センサー HC-SR04
//
// 画面は 3 つ。超音波センサーに手をかざす（12cm より近く）たびに、次の画面へ替わる。時間では替わらない。
//   CLAUDE：外の輪＝5時間枠、内の輪＝週枠。2 行目に週枠（7d）と Fable の週枠（Fb）
//   GPT   ：ChatGPT と Codex の共用枠。外の輪＝5時間枠、内の輪＝週枠
//   ROBOT ：ロボットの今月の額（円）。輪は上限 3,000 円に対する割合。2 行目は内訳（G＝Gemini、O＝OpenAI の API）
// 2026-12-21 に Codex の画面とセンサーを外し、2026-12-27 に GPT・ROBOT の画面とセンサーを戻した（本人）。
//
// PC からの入力（USBシリアル 115200bps、1行1件）：
//   U,<Claude 5時間%>,<リセットまでの分>,<Claude 週%>,<GPT 5時間%>,<リセットまでの分>,<GPT 週%>,<Fable 週%>,<ロボット今月の円>,<Gemini の円>,<OpenAI の円>
//   例: U,38,134,19,12,220,55,42,212,180,32      分からない値は -1
//   値が 6 つだけの行（古いアプリ）も読む。足りない分は「不明」にする。
//   D ＝センサーの確認用。いまの距離（cm）と、「かざした」とみなす距離を返す。 N ＝確認用。次の画面へ替える。
//   P ＝配線の確認用。2番（Echo）と 3番（Trig）の電圧を返す。
// 一度も受け取っていない間は見本の数字を出し、画面下に DEMO と表示する。

#include <Arduino.h>
#include <SPI.h>
#include <Adafruit_GFX.h>
#include <Adafruit_GC9A01A.h>
#include "digits.h"

// ---- 配線（LCD の印字 → UNO）。DIN→11、CLK→13 は固定 ----
#define PIN_CS 10
#define PIN_DC 7
#define PIN_RST 8
#define PIN_BL 9

// ---- 超音波センサー（つないでいなければ反射が返らず、画面は替わらない） ----
#define PIN_TRIG 3
#define PIN_ECHO 2
#define SONAR_NEAR_CM 12

#define BACKLIGHT 200        // 0〜255
#define STALE_MS 180000UL    // PC からの更新がこの時間途絶えたら「不明」にする
#define LIMIT_YEN 3000L      // ロボットの月の上限（アプリと同じ）

#define PAGE_CLAUDE 0
#define PAGE_GPT 1
#define PAGE_ROBOT 2
#define PAGE_COUNT 3

Adafruit_GC9A01A tft(PIN_CS, PIN_DC, PIN_RST);

const uint16_t C_BG = 0x0000;
const uint16_t C_TRACK = 0x2125;
const uint16_t C_GREY = 0x9D14;
const uint16_t C_WHITE = 0xFFFF;
const uint16_t C_GREEN = 0x3EF0;
const uint16_t C_AMBER = 0xFD84;
const uint16_t C_RED = 0xFA69;

const int16_t CX = 120, CY = 120;
const float R5_IN = 104, R5_OUT = 116;  // 外の輪
const float R7_IN = 90, R7_OUT = 97;    // 内の輪
const int16_t BIG_Y = 84;               // 大きい数字（高さ 64）
const int16_t ROW1_Y = 152;             // 1 行目（字の高さ 16）
const int16_t ROW2_Y = 172;             // 2 行目
const int16_t DOT_Y = 200;              // 画面の位置を示す点

struct Usage {
  int8_t c5;        // Claude 5時間枠の使用%（-1＝不明）
  int16_t cReset;   // 受け取った時点の、リセットまでの分（-1＝不明）
  int8_t c7;        // Claude 週枠の使用%
  int8_t g5;        // GPT 5時間枠の使用%
  int16_t gReset;
  int8_t g7;        // GPT 週枠の使用%
  int8_t fb;        // Fable 週枠の使用%
  long yen;         // ロボット今月の円（-1＝不明）
  long gem;         // うち Gemini
  long oai;         // うち OpenAI の API
};

Usage usage = {38, 134, 19, 12, 220, 55, 42, 212, 180, 32};  // 見本の数字

bool demo = true;
uint8_t page = PAGE_CLAUDE;
uint16_t nearCm = SONAR_NEAR_CM;  // これより近いと「かざした」。ふだんの距離に合わせて変わる
unsigned long dataAt = 0;  // 最後に受け取った時刻
unsigned long drawAt = 0;

// いま画面に出ている内容（同じなら描き直さない）
bool shownLabel = false;
int8_t shownRing5 = -1, shownRing7 = -1;
uint16_t shownColor5 = 0, shownColor7 = 0;
int16_t shownNumber = -100;
int16_t shownRow1 = -100;
uint16_t shownRow1Color = 0;
long shownRow2A = -100, shownRow2B = -100;
int8_t shownStatus = -1;

// 画面を替えたとき、全部を描き直させる
void forgetShown() {
  shownLabel = false;
  shownRing5 = shownRing7 = -1;
  shownNumber = -100;
  shownRow1 = -100;
  shownRow2A = shownRow2B = -100;
  shownStatus = -1;
}

uint16_t colorFor(int8_t used) {
  if (used < 0) return C_GREY;
  if (used < 50) return C_GREEN;
  if (used < 80) return C_AMBER;
  return C_RED;
}

// 輪の一部を塗る。角度は真上が0度、時計回り
void arc(float rIn, float rOut, int16_t fromDeg, int16_t toDeg, uint16_t color) {
  if (toDeg <= fromDeg) return;
  const int16_t STEP = 4;
  float a = (fromDeg - 90) * DEG_TO_RAD;
  float c = cos(a), s = sin(a);
  int16_t xi = CX + lround(rIn * c), yi = CY + lround(rIn * s);
  int16_t xo = CX + lround(rOut * c), yo = CY + lround(rOut * s);
  int16_t d = fromDeg;
  while (d < toDeg) {
    d += STEP;
    if (d > toDeg) d = toDeg;
    a = (d - 90) * DEG_TO_RAD;
    c = cos(a);
    s = sin(a);
    int16_t xi2 = CX + lround(rIn * c), yi2 = CY + lround(rIn * s);
    int16_t xo2 = CX + lround(rOut * c), yo2 = CY + lround(rOut * s);
    tft.fillTriangle(xi, yi, xo, yo, xo2, yo2, color);
    tft.fillTriangle(xi, yi, xi2, yi2, xo2, yo2, color);
    xi = xi2; yi = yi2; xo = xo2; yo = yo2;
  }
}

// 輪を使用%に合わせる。変わった分だけ塗る
void ring(float rIn, float rOut, int8_t used, int8_t &shown, uint16_t &shownColor) {
  int8_t p = used < 0 ? 0 : used;
  uint16_t color = colorFor(used);
  int16_t deg = (int16_t)p * 36 / 10;
  if (shown < 0 || color != shownColor) {
    arc(rIn, rOut, 0, deg, color);
    arc(rIn, rOut, deg, 360, C_TRACK);
  } else if (p > shown) {
    arc(rIn, rOut, (int16_t)shown * 36 / 10, deg, color);
  } else if (p < shown) {
    arc(rIn, rOut, deg, (int16_t)shown * 36 / 10, C_TRACK);
  }
  shown = p;
  shownColor = color;
}

// 1ビットの画像を描く。描く範囲を一度だけ指定して色を流し込む
// （1点ずつ位置を指定する drawBitmap より速く、配線が長くても乱れにくい）
void blit(int16_t x, int16_t y, const uint8_t *bitmap, int16_t w, int16_t h, uint16_t fg, uint16_t bg) {
  const int16_t byteWidth = (w + 7) / 8;
  tft.startWrite();
  tft.setAddrWindow(x, y, w, h);
  for (int16_t j = 0; j < h; j++) {
    const uint8_t *row = bitmap + j * byteWidth;
    int16_t i = 0;
    while (i < w) {
      bool on = pgm_read_byte(row + i / 8) & (0x80 >> (i & 7));
      int16_t run = 1;
      while (i + run < w && (bool)(pgm_read_byte(row + (i + run) / 8) & (0x80 >> ((i + run) & 7))) == on) run++;
      tft.writeColor(on ? fg : bg, run);
      i += run;
    }
  }
  tft.endWrite();
}

void digitAt(int16_t x, uint8_t d) {
  blit(x, BIG_Y, DIGITS[d], DIGIT_W, DIGIT_H, C_WHITE, C_BG);
}

void textAt(int16_t x, int16_t y, uint8_t size, uint16_t color, const char *text) {
  tft.setTextSize(size);
  tft.setTextColor(color, C_BG);
  tft.setCursor(x, y);
  tft.print(text);
}

uint8_t digitCount(int16_t v) {
  if (v < 0) return 0;
  if (v >= 1000) return 4;
  if (v >= 100) return 3;
  if (v >= 10) return 2;
  return 1;
}

// 中央の大きい数字。percent＝使用%（0〜100）、そうでなければ円（0〜9999）。-1 は不明
void bigNumber(int16_t v, bool percent) {
  if (v == shownNumber) return;
  uint8_t n = digitCount(v);
  uint8_t was = digitCount(shownNumber);
  // 2 桁までの % は置き場所が同じ。それ以外は、桁数が同じときだけ上書きで済む
  bool sameLayout = n > 0 && was > 0 && (percent ? (n <= 2 && was <= 2) : n == was);
  if (!sameLayout) tft.fillRect(40, BIG_Y, 160, DIGIT_H, C_BG);
  if (v < 0) {
    tft.fillRect(72, 112, 30, 8, C_GREY);
    tft.fillRect(112, 112, 30, 8, C_GREY);
  } else if (percent && v < 100) {
    if (v >= 10) digitAt(64, v / 10);
    else tft.fillRect(64, BIG_Y, DIGIT_W, DIGIT_H, C_BG);
    digitAt(104, v % 10);
    blit(150, 114, PERCENT, PERCENT_W, PERCENT_H, C_GREY, C_BG);
  } else {
    int16_t x = CX - n * (DIGIT_W / 2) + (n - 1) * DIGIT_W;
    int16_t rest = v;
    for (uint8_t i = 0; i < n; i++) {
      digitAt(x, rest % 10);
      rest /= 10;
      x -= DIGIT_W;
    }
  }
  shownNumber = v;
}

void label() {
  if (shownLabel) return;
  const char *name = page == PAGE_CLAUDE ? "CLAUDE" : page == PAGE_GPT ? "GPT" : "ROBOT";
  textAt(CX - (int16_t)strlen(name) * 6, 58, 2, C_GREY, name);
  shownLabel = true;
}

// 1 行目「5h 2:14」：5時間枠のリセットまで
void resetLine(int16_t mins, uint16_t color) {
  if (mins == shownRow1 && color == shownRow1Color) return;
  char buf[8] = "5h -:--";
  if (mins >= 0) {
    int16_t m = mins > 599 ? 599 : mins;
    buf[3] = '0' + m / 60;
    buf[5] = '0' + (m % 60) / 10;
    buf[6] = '0' + m % 10;
  }
  textAt(CX - 42, ROW1_Y, 2, color, buf);
  shownRow1 = mins;
  shownRow1Color = color;
}

// 1 行目「/3000yen」：ロボットの月の上限。色だけが変わる
void limitLine(uint16_t color) {
  if (shownRow1 == 0 && color == shownRow1Color) return;
  textAt(CX - 48, ROW1_Y, 2, color, "/3000yen");
  shownRow1 = 0;
  shownRow1Color = color;
}

// 使用%を 3 文字にする。「 5%」「19%」「100」「--%」
void percentCell(char *buf, long v) {
  buf[0] = ' ';
  buf[1] = '-';
  buf[2] = '%';
  buf[3] = 0;
  if (v < 0) {
    buf[0] = '-';
  } else if (v >= 100) {
    buf[0] = '1';
    buf[1] = buf[2] = '0';
  } else {
    if (v >= 10) buf[0] = '0' + v / 10;
    buf[1] = '0' + v % 10;
  }
}

// 円を 3 文字にする。「 32」「180」「 2k」「12k」「 --」。1000 円以上は千円の位まで
void yenCell(char *buf, long v) {
  buf[0] = ' ';
  buf[1] = buf[2] = '-';
  buf[3] = 0;
  if (v < 0) return;
  if (v >= 1000) {
    long k = v / 1000;
    if (k > 99) k = 99;
    if (k >= 10) buf[0] = '0' + k / 10;
    buf[1] = '0' + k % 10;
    buf[2] = 'k';
    return;
  }
  if (v >= 100) buf[0] = '0' + v / 100;
  buf[1] = v >= 10 ? '0' + (v / 10) % 10 : ' ';
  buf[2] = '0' + v % 10;
}

// 2 行目に、小さい見出し＋3 文字の値を左右に 2 つ並べる
void pairLine(const char *nameA, long a, const char *nameB, long b, bool yen) {
  if (a == shownRow2A && b == shownRow2B) return;
  char buf[4];
  textAt(66, ROW2_Y + 8, 1, C_GREY, nameA);
  if (yen) yenCell(buf, a); else percentCell(buf, a);
  textAt(80, ROW2_Y, 2, C_GREY, buf);
  textAt(126, ROW2_Y + 8, 1, C_GREY, nameB);
  if (yen) yenCell(buf, b); else percentCell(buf, b);
  textAt(140, ROW2_Y, 2, C_GREY, buf);
  shownRow2A = a;
  shownRow2B = b;
}

// 2 行目「7d  19%」：週枠の使用
void weekLine(int8_t used) {
  if (used == shownRow2A) return;
  char buf[8] = "7d  --%";
  if (used >= 0) {
    buf[3] = used >= 100 ? '1' : ' ';
    buf[4] = used >= 10 ? '0' + (used / 10) % 10 : ' ';
    buf[5] = '0' + used % 10;
  }
  textAt(CX - 42, ROW2_Y, 2, C_GREY, buf);
  shownRow2A = used;
}

// 画面下。ふだんは「いまどの画面か」の点。1＝DEMO、2＝NO PC（PCからの更新が途絶えた）のときは文字
void statusLine(int8_t status) {
  if (status == shownStatus) return;
  tft.fillRect(103, DOT_Y - 4, 35, 9, C_BG);
  if (status == 0) {
    for (uint8_t i = 0; i < PAGE_COUNT; i++) {
      tft.fillCircle(CX - 12 + i * 12, DOT_Y, 3, i == page ? C_WHITE : C_TRACK);
    }
  } else {
    textAt(CX - 15, DOT_Y - 4, 1, status == 2 ? C_RED : C_GREY, status == 1 ? "DEMO" : "NO PC");
  }
  shownStatus = status;
}

// 受け取ってからの経過を引いた、リセットまでの分
int16_t minutesLeft(int16_t resetMin, bool stale) {
  if (stale || resetMin < 0) return -1;
  long passed = (long)((millis() - dataAt) / 60000UL);
  return resetMin > passed ? (int16_t)(resetMin - passed) : 0;
}

void refresh() {
  const Usage &u = usage;
  bool stale = !demo && (millis() - dataAt > STALE_MS);
  label();
  if (page == PAGE_ROBOT) {
    long yen = stale ? -1 : u.yen;
    int8_t used = yen < 0 ? -1 : yen >= LIMIT_YEN ? 100 : (int8_t)(yen * 100 / LIMIT_YEN);
    ring(R5_IN, R5_OUT, used, shownRing5, shownColor5);
    ring(R7_IN, R7_OUT, 0, shownRing7, shownColor7);  // 内の輪は使わない。溝だけ描く
    bigNumber(yen < 0 ? -1 : yen > 9999 ? 9999 : (int16_t)yen, false);
    limitLine(colorFor(used));
    pairLine("G", stale ? -1 : u.gem, "O", stale ? -1 : u.oai, true);
  } else {
    bool claude = page == PAGE_CLAUDE;
    int8_t used5 = stale ? -1 : claude ? u.c5 : u.g5;
    int8_t used7 = stale ? -1 : claude ? u.c7 : u.g7;
    ring(R5_IN, R5_OUT, used5, shownRing5, shownColor5);
    ring(R7_IN, R7_OUT, used7, shownRing7, shownColor7);
    bigNumber(used5, true);
    resetLine(minutesLeft(claude ? u.cReset : u.gReset, stale), colorFor(used5));
    if (claude) pairLine("7d", used7, "Fb", stale ? -1 : u.fb, false);
    else weekLine(used7);
  }
  statusLine(demo ? 1 : stale ? 2 : 0);
}

void nextPage() {
  page = (page + 1) % PAGE_COUNT;
  tft.fillScreen(C_BG);
  forgetShown();
  refresh();
}

long clampField(long v, long maxValue) {
  if (v < 0) return -1;
  return v > maxValue ? maxValue : v;
}

// 物までの距離（cm）。反射が返らなければ 0
uint16_t distanceCm(unsigned long timeoutUs) {
  digitalWrite(PIN_TRIG, LOW);
  delayMicroseconds(2);
  digitalWrite(PIN_TRIG, HIGH);
  delayMicroseconds(10);
  digitalWrite(PIN_TRIG, LOW);
  return pulseIn(PIN_ECHO, HIGH, timeoutUs) / 58;
}

// "U,38,134,19,12,220,55,42,212,180,32" を読む。形が違う行は捨てる。
// 値は 6 個以上あればよい。足りない分は不明（-1）にする
void handleLine(char *line) {
  if (line[1] == 0) {
    if (line[0] == 'D') {
      Serial.print(distanceCm(30000UL));
      Serial.print(F(" near<"));
      Serial.println(nearCm);
    }
    if (line[0] == 'N') {
      nextPage();
      Serial.println(page);
    }
    // "P" は配線の確認用。2番と3番を入力にして、つながっている相手の電圧を読む
    // （センサーがつながっていれば、Echo は待機中 LOW を出すので 0。外れていれば 1）
    if (line[0] == 'P') {
      digitalWrite(PIN_TRIG, LOW);
      delay(300);  // 測定が終わって Echo が LOW に戻るのを待つ
      pinMode(PIN_ECHO, INPUT_PULLUP);
      delay(5);
      Serial.print(F("echo(2)="));
      Serial.print(digitalRead(PIN_ECHO));
      pinMode(PIN_ECHO, INPUT);
      pinMode(PIN_TRIG, INPUT_PULLUP);
      delay(5);
      Serial.print(F(" trig(3)="));
      Serial.println(digitalRead(PIN_TRIG));
      pinMode(PIN_TRIG, OUTPUT);
      digitalWrite(PIN_TRIG, LOW);
    }
    return;
  }
  if (line[0] != 'U' || line[1] != ',') return;
  long v[10];
  uint8_t count = 0;
  char *p = line + 2;
  char *end = p;
  while (count < 10) {
    v[count] = strtol(p, &end, 10);
    if (end == p) return;
    count++;
    if (*end != ',') break;
    p = end + 1;
  }
  // 最後の値の後ろに何か残る行（途中で欠けて次の行とつながった、など）は捨てる
  if (*end != 0 || count < 6) return;
  for (uint8_t i = count; i < 10; i++) v[i] = -1;
  usage.c5 = clampField(v[0], 100);
  usage.cReset = clampField(v[1], 20000);
  usage.c7 = clampField(v[2], 100);
  usage.g5 = clampField(v[3], 100);
  usage.gReset = clampField(v[4], 20000);
  usage.g7 = clampField(v[5], 100);
  usage.fb = clampField(v[6], 100);
  usage.yen = clampField(v[7], 99999);
  usage.gem = clampField(v[8], 99999);
  usage.oai = clampField(v[9], 99999);
  demo = false;
  dataAt = millis();
  refresh();
  Serial.println(F("OK"));
}

void readSerial() {
  static char buf[64];
  static uint8_t len = 0;
  while (Serial.available()) {
    char ch = Serial.read();
    if (ch == '\n' || ch == '\r') {
      buf[len] = 0;
      if (len > 0) handleLine(buf);
      len = 0;
    } else if (len < sizeof(buf) - 1) {
      buf[len++] = ch;
    } else {
      len = 0;  // 長すぎる行は捨てる
    }
  }
}

void setup() {
  Serial.begin(115200);
  pinMode(PIN_BL, OUTPUT);
  analogWrite(PIN_BL, BACKLIGHT);
  pinMode(PIN_TRIG, OUTPUT);
  pinMode(PIN_ECHO, INPUT);
  tft.begin();
  tft.setRotation(0);
  tft.fillScreen(C_BG);
  tft.setTextWrap(false);
  dataAt = millis();
  refresh();
  Serial.println(F("READY"));
}

void loop() {
  readSerial();
  unsigned long now = millis();
  // 手をかざしたら次の画面へ。2回続けて近いと測れたときだけ「かざした」とみなす。
  // 一度進んだら、3回続けて近くないと測れる（手を離す）まで次へは進まない。
  // 測り損ねが 1 回混ざっても、かざしたままで 2 画面進まないようにするため。
  // 起動したときも、近くない状態を一度見るまでは進まない（前に物が置いてあっても勝手に替わらない）
  static unsigned long sonarAt = 0;
  static uint8_t nearCount = 0, farCount = 0;
  static bool ready = false;
  // ふだんの距離。置き場所によっては、何もかざしていなくても机などの反射で近い値が出続ける
  // （2026-12-27 の実機では 7〜8cm）。約 3 秒同じ値が続いたら、それを「ふだん」として覚え、
  // それより 3cm 以上近いときだけ「かざした」とみなす。ふだんが遠い・反射なしなら 12cm のまま
  static uint16_t lastCm = 0;
  static uint8_t stable = 0;
  if (now - sonarAt > 120) {
    sonarAt = now;
    uint16_t cm = distanceCm(6000UL);  // 約1mまで
    if ((cm > lastCm ? cm - lastCm : lastCm - cm) <= 1) {
      if (stable < 25) stable++;
      if (stable == 25) {
        nearCm = (cm == 0 || cm > SONAR_NEAR_CM + 3) ? SONAR_NEAR_CM : cm > 4 ? cm - 3 : 0;
      }
    } else {
      stable = 0;
    }
    lastCm = cm;
    if (cm > 0 && cm < nearCm) {
      farCount = 0;
      if (nearCount < 2) nearCount++;
      if (nearCount == 2 && ready) {
        ready = false;
        nextPage();
      }
    } else {
      nearCount = 0;
      if (farCount < 3) farCount++;
      if (farCount == 3) ready = true;
    }
  }
  if (now - drawAt > 1000) {
    drawAt = now;
    refresh();
  }
}
