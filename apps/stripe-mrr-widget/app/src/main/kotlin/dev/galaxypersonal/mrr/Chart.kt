package dev.galaxypersonal.mrr

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.RectF

/**
 * 12-month bar chart rendered to a bitmap (RemoteViews can't draw). White-on-transparent so Samsung's lock-screen
 * monotone tint and the dark home-screen background both work. Current month is full opacity.
 */
object Chart {
  fun render(series: List<Pair<String, Long>>, currency: String, w: Int = 420, h: Int = 220): Bitmap {
    val bmp = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888)
    if (series.isEmpty()) return bmp
    val c = Canvas(bmp)
    val label = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = 0xB3FFFFFF.toInt(); textSize = h * 0.15f; textAlign = Paint.Align.CENTER }
    val axis = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = 0x99FFFFFF.toInt(); textSize = h * 0.13f }
    val bar = Paint(Paint.ANTI_ALIAS_FLAG)
    val max = (series.maxOf { it.second }).coerceAtLeast(1)
    val top = h * 0.17f; val bottom = h * 0.80f
    val n = series.size
    val slot = w.toFloat() / n
    val gap = slot * 0.22f
    c.drawText(Store.compact(max, currency), 0f, h * 0.13f, axis)
    series.forEachIndexed { i, (month, v) ->
      val barH = (bottom - top) * (v.toFloat() / max)
      val left = i * slot + gap / 2; val right = (i + 1) * slot - gap / 2
      bar.color = if (i == n - 1) 0xFFFFFFFF.toInt() else 0x80FFFFFF.toInt()
      c.drawRoundRect(RectF(left, bottom - barH.coerceAtLeast(2f), right, bottom), slot * 0.18f, slot * 0.18f, bar)
      val mm = month.substringAfter('-').toIntOrNull() ?: 0
      c.drawText("JFMAMJJASOND".getOrElse(mm - 1) { ' ' }.toString(), (left + right) / 2, h * 0.97f, label)
    }
    return bmp
  }
}
