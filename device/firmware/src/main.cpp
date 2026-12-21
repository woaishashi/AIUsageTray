// AI残量計（丸型LCD）。表示はアプリと同じ「使った割合」
// Arduino UNO + Waveshare 1.28inch LCD Module (GC9A01, 240x240)
//
// 画面：二重リング。外の輪＝5時間枠の使用、内の輪＝週枠の使用。Claude だけを出す。
// Codex は 2026-12-21 に外した（ChatGPT と枠が統合され、正しい値が取れないため）。画面の切り替えも無くした。
//
// PC からの入力（USBシリアル 115200bps、1行1件）：
//   U,<Claude 5時間枠の使用%>,<リセットまでの分>,<Claude 週枠の使用%>,<旧 Codex の3つ（読まない）>
//   例: U,38,134,19,-1,-1,-1      分からない値は -1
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

#define BACKLIGHT 200        // 0〜255
#define STALE_MS 180000UL    // PC からの更新がこの時間途絶えたら「不明」にする

Adafruit_GC9A01A tft(PIN_CS, PIN_DC, PIN_RST);

const uint16_t C_BG = 0x0000;
const uint16_t C_TRACK = 0x2125;
const uint16_t C_GREY = 0x9D14;
const uint16_t C_WHITE = 0xFFFF;
const uint16_t C_GREEN = 0x3EF0;
const uint16_t C_AMBER = 0xFD84;
const uint16_t C_RED = 0xFA69;

const int16_t CX = 120, CY = 120;
const float R5_IN = 104, R5_OUT = 116;  // 5時間枠の輪
const float R7_IN = 90, R7_OUT = 97;    // 週枠の輪

struct Usage {
  int8_t used5;      // 5時間枠の使用%（-1＝不明）
  int16_t resetMin;  // 受け取った時点の、リセットまでの分（-1＝不明）
  int8_t used7;      // 週枠の使用%（-1＝不明）
};

Usage usage = {38, 134, 19};  // 見本の数字

bool demo = true;
unsigned long dataAt = 0;  // 最後に受け取った時刻
unsigned long drawAt = 0;

// いま画面に出ている内容（同じなら描き直さない）
bool shownLabel = false;
int8_t shownRing5 = -1, shownRing7 = -1;
uint16_t shownColor5 = 0, shownColor7 = 0;
int16_t shownNumber = -100;
int16_t shownMin = -100;
int16_t shownLeft7 = -100;
int8_t shownStatus = -1;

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
  blit(x, 84, DIGITS[d], DIGIT_W, DIGIT_H, C_WHITE, C_BG);
}

// 中央の大きい数字（5時間枠の使用%）
void bigNumber(int8_t left) {
  if (left == shownNumber) return;
  bool sameLayout = shownNumber >= 0 && shownNumber < 100 && left >= 0 && left < 100;
  if (!sameLayout) tft.fillRect(58, 84, 124, DIGIT_H, C_BG);
  if (left < 0) {
    tft.fillRect(72, 112, 30, 8, C_GREY);
    tft.fillRect(112, 112, 30, 8, C_GREY);
  } else if (left >= 100) {
    digitAt(60, 1);
    digitAt(100, 0);
    digitAt(140, 0);
  } else {
    if (left >= 10) digitAt(64, left / 10);
    else tft.fillRect(64, 84, DIGIT_W, DIGIT_H, C_BG);
    digitAt(104, left % 10);
    blit(150, 114, PERCENT, PERCENT_W, PERCENT_H, C_GREY, C_BG);
  }
  shownNumber = left;
}

void label() {
  if (shownLabel) return;
  tft.setTextSize(2);
  tft.setTextColor(C_GREY, C_BG);
  tft.setCursor(CX - 6 * 6, 58);  // "CLAUDE" の 6 文字を中央に
  tft.print(F("CLAUDE"));
  shownLabel = true;
}

// 「5h 2:14」：5時間枠のリセットまで
void resetLine(int16_t mins, uint16_t color) {
  if (mins == shownMin) return;
  char buf[8] = "5h -:--";
  if (mins >= 0) {
    if (mins > 599) mins = 599;
    buf[3] = '0' + mins / 60;
    buf[5] = '0' + (mins % 60) / 10;
    buf[6] = '0' + mins % 10;
  }
  tft.setTextSize(2);
  tft.setTextColor(color, C_BG);
  tft.setCursor(CX - 42, 156);
  tft.print(buf);
  shownMin = mins;
}

// 「7d  19%」：週枠の使用
void weekLine(int8_t left) {
  if (left == shownLeft7) return;
  char buf[8] = "7d  --%";
  if (left >= 0) {
    buf[3] = left >= 100 ? '1' : ' ';
    buf[4] = left >= 10 ? '0' + (left / 10) % 10 : ' ';
    buf[5] = '0' + left % 10;
  }
  tft.setTextSize(2);
  tft.setTextColor(C_GREY, C_BG);
  tft.setCursor(CX - 42, 180);
  tft.print(buf);
  shownLeft7 = left;
}

// 画面下の小さい表示。0＝なし、1＝DEMO、2＝NO PC（PCからの更新が途絶えた）
void statusLine(int8_t status) {
  if (status == shownStatus) return;
  tft.setTextSize(1);
  tft.setTextColor(status == 2 ? C_RED : C_GREY, C_BG);
  tft.setCursor(CX - 15, 199);
  tft.print(status == 1 ? F("DEMO ") : status == 2 ? F("NO PC") : F("     "));
  shownStatus = status;
}

void refresh() {
  const Usage &u = usage;
  bool stale = !demo && (millis() - dataAt > STALE_MS);
  int8_t left5 = stale ? -1 : u.used5;  // 名前は残量計の頃のまま。中身は使用%
  int8_t left7 = stale ? -1 : u.used7;
  int16_t mins = -1;
  if (!stale && u.resetMin >= 0) {
    long passed = (long)((millis() - dataAt) / 60000UL);
    mins = u.resetMin > passed ? (int16_t)(u.resetMin - passed) : 0;
  }
  label();
  ring(R5_IN, R5_OUT, left5, shownRing5, shownColor5);
  ring(R7_IN, R7_OUT, left7, shownRing7, shownColor7);
  bigNumber(left5);
  resetLine(mins, colorFor(left5));
  weekLine(left7);
  statusLine(demo ? 1 : stale ? 2 : 0);
}

int16_t clampField(long v, long maxValue) {
  if (v < 0) return -1;
  return v > maxValue ? maxValue : v;
}

// "U,38,134,19,-1,-1,-1" を読む。形が違う行は捨てる。4 つ目以降（旧 Codex）は形だけ確かめて読まない
void handleLine(char *line) {
  if (line[0] != 'U' || line[1] != ',') return;
  long v[6];
  char *p = line + 2;
  for (uint8_t i = 0; i < 6; i++) {
    char *end;
    v[i] = strtol(p, &end, 10);
    if (end == p) return;
    if (i < 5) {
      if (*end != ',') return;
      p = end + 1;
    }
  }
  usage.used5 = clampField(v[0], 100);
  usage.resetMin = clampField(v[1], 20000);
  usage.used7 = clampField(v[2], 100);
  demo = false;
  dataAt = millis();
  refresh();
  Serial.println(F("OK"));
}

void readSerial() {
  static char buf[48];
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
  if (now - drawAt > 1000) {
    drawAt = now;
    refresh();
  }
}
