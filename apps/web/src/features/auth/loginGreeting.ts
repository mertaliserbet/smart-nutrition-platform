// Time-of-day greeting for the login heading; a first-time visitor must not see "welcome back".
export function loginGreeting(date = new Date()) {
  const hour = date.getHours()
  if (hour >= 5 && hour < 12) return 'Günaydın'
  if (hour >= 12 && hour < 18) return 'İyi günler'
  if (hour >= 18 && hour < 23) return 'İyi akşamlar'
  return 'İyi geceler'
}
