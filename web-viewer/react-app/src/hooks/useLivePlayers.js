import { useEffect, useState } from 'react'
import { io } from 'socket.io-client'
import { EMPTY_PLAYERS, subscribeToLivePlayers } from '../utils/livePlayers.mjs'

export function useLivePlayers(game, tileMapInfo) {
  const [result, setResult] = useState(null)

  useEffect(() => {
    if (!tileMapInfo || tileMapInfo.game !== game) return

    const baseUrl = import.meta.env.VITE_LIVE_SOCKET_URL || 'wss://live.truckyapp.com'
    const socket = io(`${baseUrl.replace(/\/$/, '')}/live-out`, {
      transports: ['websocket'],
    })
    const unsubscribe = subscribeToLivePlayers(socket, game, tileMapInfo, players => {
      setResult({ game, tileMapInfo, players })
    })

    return () => {
      unsubscribe()
      socket.disconnect()
    }
  }, [game, tileMapInfo])

  return result?.game === game && result.tileMapInfo === tileMapInfo
    ? result.players
    : EMPTY_PLAYERS
}
